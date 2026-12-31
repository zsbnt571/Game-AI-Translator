using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Admit only a verified boot path with a registered print filter.
// The system script is read from this installation, never shipped by Fusion.
internal static partial class ArtemisScenario
{
    internal const string LiveId="artemis-iet";
    private const string Boot="system/first.iet", Macro="system/macro.iet", Font="system/fusion-text.otf", Layer="system/lydialog.iet";
    private static readonly ConditionalWeakTable<GameInfo,LivePlan> pendingPlans=new();
    internal sealed record LivePlan(string Channel,HashSet<string> Texts)
    {
        internal bool LegacyText {get;set;}
        // A glyph remap needs the temporary font. Ruby spans use the native
        // font. A file hint is enough only when all matching uses agree.
        [Flags]
        private enum Use { Unknown=0, Body=1, Ruby=2, Inline=4 }
        private readonly HashSet<string> rubyTexts=new(StringComparer.Ordinal);
        private readonly Dictionary<string,Dictionary<string,Use>> glyphUses=new(StringComparer.OrdinalIgnoreCase);
        internal void NoteGlyphUse(string file,string text,bool ruby,bool inline=false)
        {
            if(ruby)rubyTexts.Add(text);
            if(!glyphUses.TryGetValue(file,out var usages))
                glyphUses[file]=usages=new(StringComparer.Ordinal);
            usages[text]=usages.GetValueOrDefault(text)|(ruby?Use.Ruby:inline?Use.Inline:Use.Body);
        }
        private Use Glyphs(string? file,string text)
        {
            if(string.IsNullOrEmpty(file)||file.Contains(':')||file.Any(char.IsControl))return Use.Unknown;
            file=file.Replace('\\','/');
            if(file.StartsWith("./",StringComparison.Ordinal))file=file[2..];
            return glyphUses.TryGetValue(file,out var uses)?uses.GetValueOrDefault(text):Use.Unknown;
        }
        internal bool NeedsNative(string? file,string text)
            =>rubyTexts.Contains(text)&&Glyphs(file,text) is not (Use.Body or Use.Inline);
        internal bool NativeOnly(string? file,string text)=>Glyphs(file,text)==Use.Ruby;
        internal bool MayRender(string? file,string text)=>Texts.Contains(text)&&
            (!LegacyText||text.Length!=1||Glyphs(file,text)==Use.Inline);
        // One unambiguous successor in the same linear script. Do not guess
        // across labels, choices, transfers or repeated lines with different tails.
        private readonly Dictionary<string,string?> next=new(StringComparer.Ordinal);
        internal void Record(string source,string? following)
        {
            if(next.TryGetValue(source,out var known)&&known!=following)following=null;
            next[source]=following;
        }
        private readonly Dictionary<string,Dictionary<string,string?>> byScript=new(StringComparer.OrdinalIgnoreCase);
        // The first literal in a witnessed scenario is only a scheduling hint.
        // It never establishes page identity or a successor through a branch.
        private readonly Dictionary<string,string> openings=new(StringComparer.OrdinalIgnoreCase);
        internal string? Opening(string script)
        {
            // Do not send an isolated label or ambiguous branch to the provider
            // merely because a menu or a transition mentioned this script.
            if(!openings.TryGetValue(script,out var first))return null;
            return NextAt(script,first) is {} second&&second!=first?first:null;
        }
        internal void RecordAt(string script,string source,string? following)
        {
            openings.TryAdd(script,source);
            Record(source,following);
            if(!byScript.TryGetValue(script,out var lines))
                byScript[script]=lines=new(StringComparer.Ordinal);
            if(lines.TryGetValue(source,out var other)&&other!=following)following=null;
            lines[source]=following;
        }
        internal string? Next(string source)=>next.GetValueOrDefault(source);
        internal string? NextAt(string? script,string source)
        {
            if(string.IsNullOrEmpty(script))return Next(source);
            return byScript.TryGetValue(script,out var lines)?lines.GetValueOrDefault(source):null;
        }
    }
    private static string LiveRecord(GameInfo game)=>Path.Combine(WebGameAdapter.Storage(game.ExePath),"artemis-live","install.json");
    internal static bool HasLive(GameInfo game)=>File.Exists(LiveRecord(game));
    internal static bool Installed(GameInfo game)=>OwnedGameFiles.Installed(game.ExePath,LiveRecord(game),ScenarioFilePatch.Payload);
    internal static string LiveStamp(GameInfo game)=>string.Join("|",new[]{LiveRecord(game),GameMakerGameAdapter.InGame(game.ExePath,Macro),GameMakerGameAdapter.InGame(game.ExePath,TextFilter),GameMakerGameAdapter.InGame(game.ExePath,"first.iet"),GameMakerGameAdapter.InGame(game.ExePath,Layer),GameMakerGameAdapter.InGame(game.ExePath,Font),
        GameMakerGameAdapter.InGame(game.ExePath,"system.ini"),GameMakerGameAdapter.InGame(game.ExePath,SetupName)}
        .Select(p=>new FileInfo(p) is {Exists:true} f?f.Length+":"+f.LastWriteTimeUtc.Ticks:"-"));
    private static void CheckClosed(GameInfo game)
    {
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出游戏，再准备或恢复翻译。"));
    }
    internal static void RemoveLive(GameInfo game)
    {
        pendingPlans.Remove(game);
        OwnedGameFiles.Restore(game.ExePath,LiveRecord(game),()=>CheckClosed(game));
    }
    internal static LivePlan TakeLive(GameInfo game)
    {
        if(!pendingPlans.TryGetValue(game,out var plan)||!pendingPlans.Remove(game))throw new InvalidDataException();
        return plan;
    }
    internal const string AstNotice="已找到 AST 脚本索引，未确认可用的游戏内显示接口。可尝试扫描明文。";
    internal const string LayoutNotice="无法确认分包是否完整或脚本来源是否唯一，未启用游戏内翻译。";
    internal static bool CanLive(GameInfo game)=>CanLive(game,out _);
    internal static bool CanLive(GameInfo game,out string detail)
    {
        detail=ScenarioCatalog.Plain;
        try
        {
            if(HasLive(game))return true;
            if(ScenarioFilePatch.HasRecord(game))return false;
            var root=Path.GetDirectoryName(game.ExePath)!;
            if(!Packages(root).Any())return false;
            detail=LayoutNotice;
            var volumes=Volumes(root);
            detail=volumes.Ast>0?AstNotice:ScenarioCatalog.Plain;
            if(volumes.Ast>0)return false;
            if(PossibleRoot(volumes))_=RootOverlay(game,volumes,null);
            else if(TextBoot(volumes))_=TextOverlay(game,volumes,null);
            else _=Overlay(game,null,out _,volumes);
            return true;
        }
        catch(Exception ex)when(Recoverable(ex)){return false;}
    }
    internal static void InstallLive(GameInfo game)
    {
        CheckClosed(game);
        if(HasLive(game))RemoveLive(game);
        if(game.AdapterId!=LiveId||ScenarioFilePatch.HasRecord(game))throw new InvalidDataException();
        var plan=new LivePlan("FusionArt-"+Guid.NewGuid().ToString("N"),new(StringComparer.Ordinal));
        var volumes=Volumes(Path.GetDirectoryName(game.ExePath)!);
        bool root=PossibleRoot(volumes);
        bool literal=TextBoot(volumes);
        plan.LegacyText=literal||root;
        Dictionary<string,byte[]> files;
        if(root)files=RootOverlay(game,volumes,plan);
        else
        {
            byte[]? layer=null;
            var data=literal?TextOverlay(game,volumes,plan):Overlay(game,plan,out layer,volumes);
            files=new(){[(literal?TextFilter:Macro).Replace('/',Path.DirectorySeparatorChar)]=data};
            if(layer!=null)files.Add(Path.Combine("system","lydialog.iet"),layer);
        }
        string font=Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");
        GameFontCoverage.RequireChinesePayload(font);
        byte[] fontData=File.ReadAllBytes(font);
        files.Add(Path.Combine("system","fusion-text.otf"),plan.LegacyText?ArtemisLegacyFont.Render(fontData):fontData);
        OwnedGameFiles.Install(game.ExePath,LiveRecord(game),ScenarioFilePatch.Payload,files,
            files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),()=>CheckClosed(game));
        pendingPlans.Add(game,plan);
    }
    private static byte[] Overlay(GameInfo game,LivePlan? plan,out byte[]? layer,Layout? checkedLayout=null)
    {
        layer=null;
        string root=Path.GetDirectoryName(game.ExePath)!;
        foreach(var name in new[]{Boot,Macro,Font})
        {
            var target=GameMakerGameAdapter.InGame(game.ExePath,name);
            if(File.Exists(target)||Directory.Exists(target))throw new InvalidDataException();
        }
        var volumes=checkedLayout??Volumes(root);
        var index=volumes.Scripts;
        byte[] Part(string name)
        {
            var matches=index.Where(f=>string.Equals(f.Name,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(matches.Length!=1||matches[0].Name!=name)throw new InvalidDataException();
            return matches[0].Read();
        }
        if(index.Any(f=>f.Name.Equals(Font,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException();
        bool registered=false;
        Asb(Part(Boot),(cmd,key,value,offset)=>{
            if(cmd=="call"&&key=="file"&&value==Macro)registered=true;
        });
        if(!registered)throw new InvalidDataException();
        byte[] data=Part(Macro);
        int position=FilterEnd(data);
        var scenarios=volumes.Scenarios();
        bool printable=false;
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in scenarios)
        {
            var path=GameMakerGameAdapter.InGame(game.ExePath,LooseName(f.Name));
            if(!paths.Add(path)||File.Exists(path)||Directory.Exists(path))throw new InvalidDataException();

            string? previous=null;
            foreach(var line in Asb(f.Read(),barriers:true))
            {
                string text=line.Text.Trim();
                string? current=line.Kind=="artemis-print"&&RpgTextCatalog.IsText(text)?text:null;
                printable|=current!=null;
                if(plan==null)continue;
                if(previous!=null)plan.RecordAt(f.Name,previous,current);
                if(current!=null)plan.Texts.Add(current);
                previous=current;
                if(plan.Texts.Count>100000)throw new InvalidDataException();
            }
            if(previous!=null)plan?.RecordAt(f.Name,previous,null);
        }
        if(!printable)throw new InvalidDataException();
        if(plan==null)return data;
        if(plan.Texts.Count==0)throw new InvalidDataException();
        // Optional plain companion; never replace a game's loose override.
        var layers=index.Where(f=>f.Name.Equals(Layer,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(layers.Length==1&&layers[0].Name==Layer&&layers[0].Size<=1024*1024)
        {
            string target=GameMakerGameAdapter.InGame(game.ExePath,Layer);
            if(!File.Exists(target)&&!Directory.Exists(target))
                layer=LayerOverlay(Part(Layer),plan.Channel);
        }
        return AppendFilter(data,position,plan.Channel);
    }
    // Preserve the original macro, command indices, return and button handling.
    // Only the verified two-read ASB drawing routine can receive this local overlay.
    internal static byte[]? LayerOverlay(byte[] data,string channel)
    {
        if(!channel.StartsWith("FusionArt-",StringComparison.Ordinal)||!Guid.TryParseExact(channel[10..],"N",out _))
            throw new InvalidDataException();
        int position=-1,definitions=0; bool invokes=false;
        try
        {
            Asb(data,(cmd,key,value,offset)=>
            {
                if(cmd=="calllua"&&key=="function"&&value=="lydialogPrintMessage"&&position>=0)invokes=true;
                if(cmd!="lua"||key!="script"||!value.Contains("function lydialogPrintMessage(",StringComparison.Ordinal))return;
                ++definitions;
                if(!value.TrimStart().StartsWith("function lydialogPrintMessage(e)",StringComparison.Ordinal)||
                   !value.Contains("e:var(\"t.lydialog.title\")",StringComparison.Ordinal)||
                   !value.Contains("e:var(\"t.lydialog.message\")",StringComparison.Ordinal)||
                   !value.Contains("e:tag({\"print\"",StringComparison.Ordinal)||
                   value.Contains("textfield",StringComparison.Ordinal)||
                   value.Contains("@dialog/",StringComparison.Ordinal))return;
                position=offset;
            });
            if(definitions!=1||!invokes)return null;
            return AppendScript(data,position,LayerReader.Replace("$CHANNEL",channel,StringComparison.Ordinal));
        }
        catch(Exception ex) when(Recoverable(ex)){return null;}
    }

    private const string LayerReader="""
do
    local draw=lydialogPrintMessage
    local function lookup(field,value)
        if type(value)~="string" or #value==0 or #value>512 or value:find("%c") or value:find("[&%%{}]") then return end
        local f=io.open([=[\\.\pipe\$CHANNEL]=],"r+b")
        if not f then return end
        local ok,reply=pcall(function()
            f:write("@dialog/",field,"\t",value,"\n")
            f:flush()
            return f:read("*l")
        end)
        f:close()
        if ok and reply and reply~="" then return reply end
    end
    if type(draw)=="function" and type(setmetatable)=="function" then
        function lydialogPrintMessage(e,...)
            local view={}
            local translated=false
            function view:var(name,...)
                local field=name=="t.lydialog.title" and "title" or name=="t.lydialog.message" and "message"
                if not field then return e:var(name,...) end
                local value=e:var(name,...)
                local ok,result=pcall(lookup,field,value)
                translated=ok and result and result~=value
                return ok and result or value
            end
            function view:tag(tag,...)
                if translated and type(tag)=="table" and tag[1]=="print" then
                    pcall(function() e:tag({"font",face="system/fusion-text.otf"}) end)
                end
                return e:tag(tag,...)
            end
            setmetatable(view,{__index=function(_,k)
                local member=e[k]
                if type(member)=="function" then return function(_,...) return member(e,...) end end
                return member
            end})
            return draw(view,...)
        end
    end
end
""";
    internal static int FilterEnd(byte[] data)
    {
        int start=-1;
        bool applied=false;
        Asb(data,(cmd,key,value,offset)=>{
            if(cmd=="calllua"&&key=="function"&&value=="setFilters"&&start>=0)applied=true;
            if(cmd!="lua"||key!="script"||!value.Contains(":setTagFilter(tagFilters)",StringComparison.Ordinal))return;
            if(start!=-1||!value.Contains("function tagFilters.print(",StringComparison.Ordinal)||
               value.Contains("fusion-text.otf",StringComparison.Ordinal))throw new InvalidDataException();
            start=offset;
        });
        if(!applied)throw new InvalidDataException();
        return start;
    }
    internal static byte[] AppendFilter(byte[] data,int position,string channel)
    {
        if(!channel.StartsWith("FusionArt-",StringComparison.Ordinal)||!Guid.TryParseExact(channel[10..],"N",out _))
            throw new InvalidDataException();
        return AppendScript(data,position,Filter.Replace("$CHANNEL",channel,StringComparison.Ordinal));
    }
    // A display hint, never used to select translations. Only numbers are
    // inserted in the macro. Untranslated Japanese lines keep their own face.
    private static long FontHint(string text)
    {
        long hint=0;
        foreach(var b in Strict.GetBytes(text))hint=(hint*131+b)%2147483647;
        return hint;
    }
    internal static byte[] FontOverlay(byte[] data,IEnumerable<string> translated)
    {
        var keys=string.Join(',',translated.Select(FontHint).Distinct().Order().Select(n=>"["+n.ToString(System.Globalization.CultureInfo.InvariantCulture)+"]=true"));
        return AppendScript(data,FilterEnd(data),"""
do
    local type,pairs,pcall,ipairs=type,pairs,pcall,ipairs
    local translated={$HINTS}
    local function matching(s)
        if type(s)~="string" or #s>24000 then return false end
        local hint=0
        for i=1,#s do hint=(hint*131+s:byte(i))%2147483647 end
        return translated[hint]
    end
    local original=tagFilters.print
    tagFilters.print=function(engine,tag)
        if matching(tag.data) then
            pcall(function() engine:tag({"font",face="system/fusion-text.otf"}) end)
        end
        return original(engine,tag)
    end
end
""".Replace("$HINTS",keys,StringComparison.Ordinal));
    }
    private static byte[] AppendScript(byte[] data,int position,string script)
    {
        int len=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position-4));
        int end=checked(position+len);
        byte[] extra=Strict.GetBytes("\n"+script+"\n");
        if(data.Length+extra.Length>Limit||len+extra.Length>Limit||data[end]!=0)throw new InvalidDataException();
        var result=new byte[data.Length+extra.Length];
        data.AsSpan(0,end).CopyTo(result);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(position-4),len+extra.Length);
        extra.CopyTo(result,end);
        data.AsSpan(end).CopyTo(result.AsSpan(end+extra.Length));
        return result;
    }
    // Preserve command indices, the original tag and its handler. The optional
    // scenario ID is a lookup key only. Never open it or evaluate a reply as Lua.
    private const string Filter=FilterBody+"\n    pcall(query,\"\")\nend";
    private const string FilterBody="""
do
    local type,pairs,pcall,io=type,pairs,pcall,io
    local original=tagFilters.print
    local function query(value)
        local f=io.open([=[\\.\pipe\$CHANNEL]=],"r+b")
        if not f then return end
        local ok,reply=pcall(function()
            f:write(value,"\n")
            f:flush()
            return f:read("*l")
        end)
        f:close()
        if ok then return reply end
    end
    -- Only a relative scenario identifier is used as a lookup key. Some
    -- engine versions do not expose a stack. Keep the text-only protocol then.
    local function script(engine)
        local frames=engine:getScriptStack()
        local entry=frames[#frames]
        local name=entry and entry.file
        if type(name)~="string" or #name>512 or name:find("%c") then return end
        name=name:gsub("\\","/"):gsub("^%./","")
        if name:lower():match("^scenario/.+%.iet$") and not name:find("..",1,true) and not name:find(":",1,true) then return name end
    end
    -- Some engines call a platform or transition filter during scene setup.
    -- A scenario-only hint returns immediately, without waiting for translation.
    -- Never create a new engine filter or change its arguments or return values.
    local seen={}
    local function hint(engine)
        local file=script(engine)
        if file and not seen[file] then
            seen[file]=true
            query(file.."\t")
        end
    end
    local function observe(name)
        local fn=rawget and rawget(tagFilters,name)
        if type(fn)~="function" then return end
        tagFilters[name]=function(engine,...)
            pcall(hint,engine)
            return fn(engine,...)
        end
    end
    observe("getos")
    observe("wasm_getos")
    observe("trans")
    -- A native prompt is separate from story text. Ask only about plain
    -- title/message fields; never pass edits, variables or commands to the host.
    local dialog=rawget and rawget(tagFilters,"dialog")
    if type(dialog)=="function" then
        local function labels(tag)
            if type(tag)~="table" or tag.textfield~=nil then return end
            local copy
            local function translate(field)
                local v=tag[field]
                if type(v)~="string" or #v<1 or #v>512 or v:find("%c") or v:find("[&%%{}]") then return end
                local translated=query("@dialog/"..field.."\t"..v)
                if not translated or translated=="" or translated==v then return end
                if not copy then
                    copy={}
                    for k,value in pairs(tag) do copy[k]=value end
                end
                copy[field]=translated
            end
            translate("message")
            translate("title")
            return copy
        end
        tagFilters.dialog=function(engine,tag,...)
            local ok,copy=pcall(labels,tag)
            return dialog(engine,ok and copy or tag,...)
        end
        local layer=rawget(tagFilters,"lydialog")
        if type(layer)=="function" then
            tagFilters.lydialog=function(engine,tag,...)
                local ok,copy=pcall(labels,tag)
                return layer(engine,ok and copy or tag,...)
            end
        end
    end
    local function adapt(engine,tag)
        local text=tag.data
        if type(text)~="string" or #text==0 or #text>24000 or text:find("%c") then return end
        local known,file=pcall(script,engine)
        if known and file then seen[file]=true end
        local result=query(known and file and (file.."\t"..text) or text)
        if not result or result=="" or result==text then return end
        -- A leading tab is a control byte, forbidden in literal translations.
        -- Only the legacy print path without an existing handler can use it.
        local native=not original and result:sub(1,1)=="\t"
        if native then
            result=result:sub(2)
            if result=="" or result==text then return end
        end
        if result:find("%c") then return end
        local copy={}
        for k,v in pairs(tag) do copy[k]=v end
        copy.data=result
        if not native then engine:tag({"font",face="system/fusion-text.otf"}) end
        return copy,native
    end
    tagFilters.print=function(engine,tag)
        local ok,changed,native=pcall(adapt,engine,tag)
        if original then return original(engine,ok and changed or tag) end
        if not ok or not changed then return 0 end
        local drawn=pcall(function() engine:tag({"print",data=changed.data}) end)
        if not native then pcall(function() engine:tag({"/font"}) end) end
        return drawn and 1 or 0
    end
""";
}

