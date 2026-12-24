using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Only the plain PF6 / ASB boot path with a registered print filter is eligible.
// The system script is read from this installation, never shipped by Fusion.
internal static partial class ArtemisScenario
{
    internal const string LiveId="artemis-iet";
    private const string Boot="system/first.iet", Macro="system/macro.iet", Font="system/fusion-text.otf";
    private static readonly ConditionalWeakTable<GameInfo,LivePlan> pendingPlans=new();
    internal sealed record LivePlan(string Channel,HashSet<string> Texts)
    {
        // One unambiguous successor in the same linear script. Do not guess
        // across labels, choices, transfers or repeated lines with different tails.
        private readonly Dictionary<string,string?> next=new(StringComparer.Ordinal);
        internal void Record(string source,string? following)
        {
            if(next.TryGetValue(source,out var known)&&known!=following)following=null;
            next[source]=following;
        }
        private readonly Dictionary<string,Dictionary<string,string?>> byScript=new(StringComparer.OrdinalIgnoreCase);
        internal void RecordAt(string script,string source,string? following)
        {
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
    internal static string LiveStamp(GameInfo game)=>string.Join("|",new[]{LiveRecord(game),GameMakerGameAdapter.InGame(game.ExePath,Macro),GameMakerGameAdapter.InGame(game.ExePath,Font)}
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
    internal static bool CanLive(GameInfo game)
    {
        try
        {
            if(HasLive(game))return true;
            if(ScenarioFilePatch.HasRecord(game))return false;
            _=Overlay(game,null);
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
        var data=Overlay(game,plan);
        string font=Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");
        GameFontCoverage.RequireChinesePayload(font);
        var files=new Dictionary<string,byte[]>{
            {Path.Combine("system","macro.iet"),data},
            {Path.Combine("system","fusion-text.otf"),File.ReadAllBytes(font)}};
        OwnedGameFiles.Install(game.ExePath,LiveRecord(game),ScenarioFilePatch.Payload,files,
            files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),()=>CheckClosed(game));
        pendingPlans.Add(game,plan);
    }
    private static byte[] Overlay(GameInfo game,LivePlan? plan)
    {
        string root=Path.GetDirectoryName(game.ExePath)!;
        foreach(var name in new[]{Boot,Macro,Font})
        {
            var target=GameMakerGameAdapter.InGame(game.ExePath,name);
            if(File.Exists(target)||Directory.Exists(target))throw new InvalidDataException();
        }
        using var s=File.OpenRead(Single(root));
        var index=Index(s,true).ToArray();
        byte[] Part(string name)
        {
            var matches=index.Where(f=>string.Equals(f.Name,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(matches.Length!=1||matches[0].Name!=name)throw new InvalidDataException();
            s.Position=matches[0].Offset;
            return Bytes(s,matches[0].Size);
        }
        if(index.Any(f=>f.Name.Equals(Font,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException();
        bool registered=false;
        Asb(Part(Boot),(cmd,key,value,offset)=>{
            if(cmd=="call"&&key=="file"&&value==Macro)registered=true;
        });
        if(!registered)throw new InvalidDataException();
        byte[] data=Part(Macro);
        int position=FilterEnd(data);
        var scenarios=index.Where(f=>IsScenario(f.Name)).ToArray();
        if(scenarios.Length is 0 or >4096 ||scenarios.Sum(f=>(long)f.Size)>128L*1024*1024)throw new InvalidDataException();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in scenarios)
        {
            var path=GameMakerGameAdapter.InGame(game.ExePath,LooseName(f.Name));
            if(!paths.Add(path)||File.Exists(path)||Directory.Exists(path))throw new InvalidDataException();
            if(plan==null)continue;
            s.Position=f.Offset;
            string? previous=null;
            foreach(var line in Asb(Bytes(s,f.Size),barriers:true))
            {
                string text=line.Text.Trim();
                string? current=line.Kind=="artemis-print"&&RpgTextCatalog.IsText(text)?text:null;
                if(previous!=null)plan.RecordAt(f.Name,previous,current);
                if(current!=null)plan.Texts.Add(current);
                previous=current;
                if(plan.Texts.Count>100000)throw new InvalidDataException();
            }
            if(previous!=null)plan.RecordAt(f.Name,previous,null);
        }
        if(plan==null)return data;
        if(plan.Texts.Count==0)throw new InvalidDataException();
        return AppendFilter(data,position,plan.Channel);
    }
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
    private const string Filter="""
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
    local function adapt(engine,tag)
        local text=tag.data
        if type(text)~="string" or #text==0 or #text>24000 or text:find("%c") then return end
        local known,file=pcall(script,engine)
        local result=query(known and file and (file.."\t"..text) or text)
        if not result or result=="" or result==text then return end
        local copy={}
        for k,v in pairs(tag) do copy[k]=v end
        copy.data=result
        engine:tag({"font",face="system/fusion-text.otf"})
        return copy
    end
    tagFilters.print=function(engine,tag)
        local ok,changed=pcall(adapt,engine,tag)
        return original(engine,ok and changed or tag)
    end
    pcall(query,"")
end
""";
}

