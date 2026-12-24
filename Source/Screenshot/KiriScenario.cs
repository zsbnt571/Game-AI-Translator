using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static class KiriScenario
{
    internal const string Boundary="测试接入。可预译明文 KAG 脚本，在读取工具中添加或移除独立译文补丁。";
    static bool Loose(string root)=>Folder(Path.Combine(root,"data")) && Regular(Path.Combine(root,"data","startup.tjs"))
        && Find(Path.Combine(root,"data","scenario"),"*.ks",true).Any();
    internal static bool Supports(string engine)=> engine is "KiriKiri" or "KiriKiri 2" or "KiriKiri Z";
    internal static string Version(string exe)
    {
        var description=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription??"";
        return description.Contains("KIRIKIRI) Z core",StringComparison.OrdinalIgnoreCase)?"KiriKiri Z"
            :description.Contains("KIRIKIRI) 2 core",StringComparison.OrdinalIgnoreCase)?"KiriKiri 2":"KiriKiri";
    }
    internal static bool Detect(string root,string exe) => Loose(root)
        || Find(root,"*.xp3").Take(16).Any(f=>Magic(f,KiriArchive.Header))
        || KiriArchive.AttachedOffset(exe)>0;

    // Read a literal caption only on a positioned control with a navigation
    // target or a click expression. Skip values inside expressions and macros.
    static Line? ButtonCaption(string tag,int offset)
    {
        if(!tag.Contains("caption",StringComparison.OrdinalIgnoreCase))return null;
        int i=0;
        while(i<tag.Length && char.IsWhiteSpace(tag[i]))i++;
        int command=i;
        while(i<tag.Length && !char.IsWhiteSpace(tag[i]))i++;
        if(i==command || tag[command..i].ToLowerInvariant() is "eval" or "emb" or "if" or "elseif" or "script")return null;
        bool x=false,y=false,action=false;
        Line? label=null;
        while(i<tag.Length)
        {
            while(i<tag.Length && char.IsWhiteSpace(tag[i]))i++;
            if(i==tag.Length)break;
            int key=i;
            while(i<tag.Length && (char.IsLetterOrDigit(tag[i]) || tag[i]=='_'))i++;
            if(key==i)return null;
            var name=tag[key..i].ToLowerInvariant();
            while(i<tag.Length && char.IsWhiteSpace(tag[i]))i++;
            if(i==tag.Length || tag[i++]!='=')return null;
            while(i<tag.Length && char.IsWhiteSpace(tag[i]))i++;
            if(i==tag.Length)return null;
            char quote=tag[i] is '"' or '\'' ? tag[i++] : '\0';
            int begin=i;
            while(i<tag.Length && (quote=='\0' ? !char.IsWhiteSpace(tag[i]) || (name=="caption"&&tag[i]=='\u3000') : tag[i]!=quote))
            {
                if(tag[i]=='\\' && quote!='\0' && i+1<tag.Length)i++;
                i++;
            }
            int end=i;
            if(quote!='\0' && (i==tag.Length || (++i<tag.Length && !char.IsWhiteSpace(tag[i]))))return null;
            if(begin==end)continue;
            if(name is "x" or "left")x=true;
            if(name is "y" or "top")y=true;
            if(name is "target" or "tar" or "exp" or "onclick")action=true;
            if(name=="fusioncapface")return null;
            if(name!="caption")continue;
            var value=tag[begin..end];
            if(label!=null || !LiteralCaption(value) || !RpgTextCatalog.IsText(value))return null;
            label=new(offset+begin,value,"kag-button");
        }
        return x && y && action ? label : null;
    }
    static bool LiteralCaption(string s)=>s.Length is >0 and <=256 && s==s.Trim()
        && s[0] is not ('&' or '%' or '*' or '@' or ';')
        && !s.Any(c=>c is '"' or '\\' or '[' or ']' or '\u2028' or '\u2029' || char.IsControl(c));
    internal static string? RenderCaption(string value,char delimiter)
    {
        if(!LiteralCaption(value))return null;
        if(delimiter is '"' or '\'')return value.Contains(delimiter)?null:value;
        return "\""+value+"\"";
    }
    // Offsets refer to the unmodified decoded source. Unknown tag bodies, script
    // sections, labels, expressions and non-display attributes are never translation targets.
    internal static IEnumerable<Line> Lines(string body)
    {
        string? block=null;
        bool choice=false;
        void Tag(string tag)
        {
            string cmd=tag.Trim().Split([' ','\t'],2)[0].ToLowerInvariant();
            if(block!=null){if(cmd==block)block=null;return;}
            if(cmd is "iscript" or "macro" or "ignore")block=cmd=="iscript"?"endscript":"end"+cmd;
            if(cmd=="link")choice=true;
            if(cmd=="endlink")choice=false;
        }
        int offset=0;
        foreach(string raw in body.Split('\n'))
        {
            int origin=offset;offset+=raw.Length+1;
            string line=raw.TrimEnd('\r');
            var trim=line.TrimStart();
            if(trim.Length==0 || trim[0] is ';' or '*')continue;
            if(trim[0]=='@')
            {
                var command=trim[1..];
                bool outer=block==null;Tag(command);
                if(outer && block==null && ButtonCaption(command,origin+line.Length-trim.Length+1) is {} caption)yield return caption;
                continue;
            }
            if(block!=null)
            {
                // A KAG newline continuation belongs to the command, not dialogue.
                var command=trim.AsSpan().TrimEnd();
                if(command.EndsWith("\\",StringComparison.Ordinal))command=command[..^1].TrimEnd();
                if(command.Equals("["+block+"]",StringComparison.OrdinalIgnoreCase))block=null;
                continue;
            }
            for(int i=0;i<line.Length;)
            {
                if(line[i]=='[')
                {
                    if(i+1<line.Length && line[i+1]=='[')break;
                    int start=++i;char quote='\0';
                    for(;i<line.Length;i++)
                    {
                        var c=line[i];
                        if(quote!='\0'){if(c==quote)quote='\0';else if(c=='\\')i++;continue;}
                        if(c is '"' or '\'')quote=c;
                        if(c==']')break;
                    }
                    if(i>=line.Length)throw new InvalidDataException();
                    string tag=line[start..i];Tag(tag);i++;
                    if(block!=null)break;
                    if(ButtonCaption(tag,origin+start) is {} caption)yield return caption;
                    continue;
                }
                int pos=i;
                while(i<line.Length && line[i]!='[')i++;
                var span=line[pos..i];string value=span.Trim();
                if(value.Length==0 || value.Contains(']') || value[0] is '&' or '%' or '@' or '*' or ';')continue;
                yield return new(origin+pos+span.Length-span.TrimStart().Length,value,choice?"kag-choice":"kag-text");
            }
        }
        if(block!=null)throw new InvalidDataException();
    }
    // Newer TVP cores reject the old archive separator, even for an otherwise
    // valid XP3. Check the loader without running it or modifying game scripts.
    internal static bool LegacyPatchLoader(byte[] raw)
    {
        string text;
        try { text=Decode(raw,out _,true); }
        catch(Exception ex) when(ex is InvalidDataException or DecoderFallbackException){return false;}
        const RegexOptions options=RegexOptions.Multiline|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
        return Regex.IsMatch(text,"""^[ \t]*useArchiveIfExists\s*\(\s*["']patch\.xp3["']\s*\)""",options)
            && Regex.IsMatch(text,"""^[ \t]*Storages\s*\.\s*addAutoPath\s*\(\s*\w+\s*\+\s*["']#["']\s*\)""",options)
            && !Regex.IsMatch(text,"""^[ \t]*Storages\s*\.\s*addAutoPath\s*\(\s*\w+\s*\+\s*["']>["']\s*\)""",options);
    }
    static bool ModernCore(string exe)
    {
        var info=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
        return Version(exe) switch
        {
            "KiriKiri Z"=>true,
            "KiriKiri 2"=>info.FileMajorPart==2 && info.FileMinorPart>=20,
            _=>false
        };
    }
    internal static void Read(string root,ScenarioCatalog scan,string exe,Action<string,string,string,byte[],Line[]>? script=null,
        Action<byte[]>? inspectLoader=null,KiriPatchLayout? layout=null)
    {
        var sources=new Dictionary<string,(string File,byte[] Data)>(StringComparer.OrdinalIgnoreCase);
        void Collect(string file,string name,byte[] raw)
        {
            if(sources.TryGetValue(name,out var prior)&&
                KiriPatchLayout.Order(file)<=KiriPatchLayout.Order(prior.File))
            {
                scan.Issue(file+"::"+name);
                return;
            }
            if(sources.Count>=10000&&!sources.ContainsKey(name))throw new InvalidDataException();
            sources[name]=(file,raw);
        }
        void Parse(string file,string name,byte[] bytes)
        {
            var body=Decode(bytes,out string encoding,true);
            var lines=Lines(body).Take(100001).ToArray();
            if(lines.Length>100000)throw new InvalidDataException();
            scan.Add(file,name,bytes,encoding,lines);
            script?.Invoke(file,name,body,bytes,lines);
        }
        string data=Path.Combine(root,"data");
        if(Loose(root))
        {
            if(inspectLoader!=null)
            {
                foreach(string dir in new[]{data,Path.Combine(data,"system")})
                {
                    var loader=Path.Combine(dir,"Initialize.tjs");
                    if(!Folder(dir)||!Regular(loader))continue;
                    using var input=File.OpenRead(loader);
                    if(input.Length<=1048576)inspectLoader(Bytes(input,input.Length));
                }
            }
            foreach(string f in Find(Path.Combine(data,"scenario"),"*.ks",true))
                scan.Try(f,()=>{
                    using var s=File.OpenRead(f);scan.Reserve(s.Length);
                    Collect(f,Path.GetRelativePath(data,f).Replace('\\','/'),Bytes(s,s.Length));
                });
        }
        // Existing loose projects and external data archives keep precedence.
        if(!Loose(root) && !Regular(Path.Combine(root,"data.xp3")))
        {
            scan.Try(exe,()=>{
                long origin=KiriArchive.AttachedOffset(exe);
                if(origin>0)KiriArchive.Read(exe,scan,(name,raw)=>Collect(exe,name,raw),origin,inspectLoader);
            });
        }
        string? own=OwnedGameFiles.CreatedFile(exe,Record(exe),"kag-xp3-v1");
        string? temporary=KiriLivePatch.Owned(exe);
        foreach(string f in Find(root,"*.xp3").OrderBy(KiriPatchLayout.Order))
        {
            if(Path.GetFileName(f).Equals(own,StringComparison.OrdinalIgnoreCase)||
                Path.GetFileName(f).Equals(temporary,StringComparison.OrdinalIgnoreCase))continue;
            layout?.Existing(f);
            var loader=!Loose(root) && Path.GetFileName(f).Equals("data.xp3",StringComparison.OrdinalIgnoreCase)?inspectLoader:null;
            scan.Try(f,()=>KiriArchive.Read(f,scan,(name,raw)=>Collect(f,name,raw),inspectLoader:loader));
        }
        // Resolve by full member path before parsing. Two language directories
        // may have identically named scripts. Only a higher layer can shadow one.
        foreach(var (name,source) in sources)
            scan.Try(source.File+"::"+name,()=>Parse(source.File,name,source.Data));
    }

    static string Record(string exe)=>Path.Combine(WebGameAdapter.Storage(exe),"kag","install.json");
    static void Stopped(GameInfo game)
    {
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出游戏，再准备或恢复翻译。"));
    }
    internal static void Restore(GameInfo game) => OwnedGameFiles.Restore(game.ExePath,Record(game.ExePath),()=>Stopped(game));
    internal static bool HasRecord(GameInfo game)=>File.Exists(Record(game.ExePath));
    // Some Z message layers use a Japanese face that draws full-width glyphs
    // but gives Latin letters zero advance. Change only the face of translated
    // runs, preserving KAG's current size, colour and the original commands.
    static string Face(char c)=>c switch {
            >= '\u3040' and <= '\u30ff' or >= '\uff66' and <= '\uff9f'=>"Yu Gothic",
            >= '\uac00' and <= '\ud7af' or >= '\u1100' and <= '\u11ff' or >= '\u3130' and <= '\u318f'=>"Malgun Gothic",
            >= '\u3400' and <= '\u9fff' or >= '\u3000' and <= '\u303f' or >= '\uff01' and <= '\uff65' or >= '\uf900' and <= '\ufaff'=>"Microsoft YaHei",
            _=>"Segoe UI"
        };
    // Never put translation data into an expression. A numeric marker on a
    // translated caption selects one of the same four faces as the dialogue.
    static readonly string[] CaptionFaces=["Segoe UI","Microsoft YaHei","Yu Gothic","Malgun Gothic"];
    internal static int CaptionFace(string value)=>value.Select(c=>Array.IndexOf(CaptionFaces,Face(c))).Max();
    // Only standalone forwarding buttons in KAG caption macros. Setting a
    // missing or incompatible link must never abort the original macro.
    internal static string CaptionFonts(string body)
    {
        if(!body.Contains("mp.caption",StringComparison.OrdinalIgnoreCase))return body;
        string patch="\r\n[eval cond=\"mp.fusioncapface !== void\" exp=\"(function(index){ try { "
            +"kag.current.links[kag.current.links.count-1].object.font.face="
            +"['"+string.Join("','",CaptionFaces)+"'][index]; } catch(e) {} })(+mp.fusioncapface)\"]";
        bool macro=false,script=false;
        var lines=body.Split('\n');
        for(int i=0;i<lines.Length;i++)
        {
            string line=lines[i].Trim();
            if(script)script=!line.Equals("[endscript]",StringComparison.OrdinalIgnoreCase);
            else if(line.Equals("[iscript]",StringComparison.OrdinalIgnoreCase))script=true;
            else if(line.StartsWith("[macro ",StringComparison.OrdinalIgnoreCase))macro=true;
            else if(line.Equals("[endmacro]",StringComparison.OrdinalIgnoreCase))macro=false;
            else if(macro && line.StartsWith("[button * ",StringComparison.OrdinalIgnoreCase) &&
                line.EndsWith(']') && line.IndexOf(']')==line.Length-1 &&
                !line.Contains("cond",StringComparison.OrdinalIgnoreCase))
                lines[i]=lines[i].Insert(lines[i].TrimEnd('\r').Length,patch);
        }
        return string.Join('\n',lines);
    }
    internal static string DisplayRuns(string text)
    {
        var result=new StringBuilder();
        string face="";
        for(int start=0;start<text.Length;)
        {
            string next=Face(text[start]);
            int end=start+1;
            while(end<text.Length && Face(text[end])==next)end++;
            if(face!=next)result.Append("[font face=\"").Append(next).Append("\"]");
            result.Append(text,start,end-start);face=next;start=end;
        }
        return result.Append("[font face=user]").ToString();
    }
    internal static void Install(GameInfo game,IReadOnlyDictionary<string,string> saved,CancellationToken token)
    {
        Stopped(game);
        string root=Path.GetDirectoryName(Path.GetFullPath(game.ExePath))!;
        if(!Supports(game.Engine) || !Detect(root,game.ExePath) || HasRecord(game) || KiriLivePatch.HasRecord(game))
            throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        var scripts=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var layout=new KiriPatchLayout();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicate=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var translatedScripts=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var scan=new ScenarioCatalog(token,default,"");
        bool unsafeInput=false,legacyLoader=false,hasButtons=false;long total=0;
        var macros=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        Read(root,scan,game.ExePath,(_,name,body,bytes,rows)=>{
            if(!KiriArchive.SafeName(name)){unsafeInput=true;return;}
            if(!names.Add(Path.GetFileName(name)))duplicate.Add(Path.GetFileName(name));
            layout.Inspect(body,false);
            StringBuilder buffer=new();int pos=0;
            foreach(var row in rows)
            {
                if(!saved.TryGetValue(row.Text,out var t) || string.IsNullOrWhiteSpace(t) || t==row.Text || t.Length>6000 ||
                    t.TrimStart()[0] is ';' or '*' or '@' or '&' or '%' || t.Any(c=>c is '[' or ']' or '\u2028' or '\u2029' || char.IsControl(c)))continue;
                string? rendered=row.Kind=="kag-button" ? RenderCaption(t,body[row.Position-1])
                    : game.Engine=="KiriKiri Z" ? DisplayRuns(t) : t;
                if(rendered==null)continue;
                buffer.Append(body,pos,row.Position-pos).Append(rendered);
                pos=row.Position+row.Text.Length;
                if(game.Engine=="KiriKiri Z" && row.Kind=="kag-button")
                {
                    char delimiter=body[row.Position-1];
                    if(delimiter is '"' or '\''){buffer.Append(delimiter);pos++;}
                    buffer.Append(" fusioncapface=").Append((char)('0'+CaptionFace(t)));
                    hasButtons=true;
                }
                if(buffer.Length>Limit/2)throw new InvalidDataException();
            }
            bool macro=game.Engine=="KiriKiri Z" && body.Contains("mp.caption",StringComparison.OrdinalIgnoreCase)
                && body.Contains("[button * ",StringComparison.OrdinalIgnoreCase);
            if(!macro && pos==0)return;
            string result=pos==0 ? body : buffer.Append(body,pos,body.Length-pos).ToString();
            if(macro)macros[name]=result;
            if(pos==0)return;
            var translated=new UnicodeEncoding(false,false,true).GetBytes("\uFEFF"+result);
            if((total+=translated.Length)>64*1024*1024)throw new InvalidDataException();
            translatedScripts.Add(name,translated);
        },raw=>{
            legacyLoader|=ModernCore(game.ExePath)&&LegacyPatchLoader(raw);
            try{layout.Inspect(Decode(raw,out _,true),true);}
            catch(Exception e)when(e is InvalidDataException or DecoderFallbackException)
            {
                // A compiled initializer gives no evidence that a second archive
                // is loaded. Preserve the original single-patch behaviour.
            }
        },layout);
        string patch=layout.Next();
        foreach(string existing in Directory.EnumerateFileSystemEntries(root,"patch*.xp3"))
            if(!Regular(existing)||KiriPatchLayout.Order(existing)<0)throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        if(legacyLoader)
            throw new IOException(UiLanguage.Text("游戏的补丁加载脚本与运行核心不兼容，未写入补丁。"));
        if(unsafeInput || scan.Incomplete || translatedScripts.Count==0)
            throw new IOException(UiLanguage.Text("脚本不完整、重名或没有可用译文，未写入。"));
        if(hasButtons)foreach(var (name,body) in macros)
        {
            string patched=CaptionFonts(body);
            if(patched==body)continue;
            if(translatedScripts.TryGetValue(name,out var original))total-=original.Length;
            var bytes=new UnicodeEncoding(false,false,true).GetBytes("\uFEFF"+patched);
            if((total+=bytes.Length)>64*1024*1024)throw new InvalidDataException();
            translatedScripts[name]=bytes;
        }
        foreach(var (name,bytes) in translatedScripts)
            if(!scripts.TryAdd(layout.Entry(patch,name,!duplicate.Contains(Path.GetFileName(name))),bytes))
                throw new IOException(UiLanguage.Text("脚本不完整、重名或没有可用译文，未写入。"));
        var data=KiriArchive.Build(scripts);
        token.ThrowIfCancellationRequested();
        OwnedGameFiles.Install(game.ExePath,Record(game.ExePath),"kag-xp3-v1",
            new Dictionary<string,byte[]>{{patch,data}},new HashSet<string>{patch},()=>Stopped(game));
    }
}
