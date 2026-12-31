using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static class KiriScenario
{
    internal const string Boundary="测试接入。可预译明文 KAG 脚本，在读取工具中添加或移除独立译文补丁。";
    internal const string SignatureNotice="检测到签名文件，未确认可用的 KAG 脚本扩展。仅扫描可读取的原文，不写入补丁。";
    internal const string ProtectedNotice="XP3 条目带保护标记，未读取内容。";
    internal static bool OnlyProtectedScenarios(string root)
    {
        // A separate patch or loose script could still expose readable text.
        // Draw a negative conclusion only from a single complete data index.
        try
        {
            if(Loose(root))return false;
            var archives=Find(root,"*.xp3").Take(2).ToArray();
            if(archives.Length!=1||!Path.GetFileName(archives[0]).Equals("data.xp3",StringComparison.OrdinalIgnoreCase))return false;
            bool locked=false,clear=false;
            KiriArchive.Read(archives[0],new ScenarioCatalog(CancellationToken.None,default,""),(_,_)=>throw new InvalidDataException(),
                indexOnly:protectedEntry=>{if(protectedEntry)locked=true;else clear=true;});
            return locked&&!clear;
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    internal static bool Signed(string root)=>Directory.EnumerateFileSystemEntries(root,"*.sig").Any();
    internal static bool AllowStatic(GameInfo game)
    {
        try{return Supports(game.Engine)&&game.Details is not (ProtectedNotice or ScenarioCatalog.Plain)&&!Signed(Path.GetDirectoryName(game.ExePath)!)&&!KiriLivePatch.HasRecord(game)&&KiriDrawing.Read(game.ExePath)==null;}
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    static bool Loose(string root)=>Folder(Path.Combine(root,"data")) && Regular(Path.Combine(root,"data","startup.tjs"))
        && Find(Path.Combine(root,"data","scenario"),"*.ks",true).Any();
    internal static bool Supports(string engine)=> engine is "KiriKiri" or "KiriKiri 2" or "KiriKiri Z";
    // A branded executable may use its title as FileDescription while
    // retaining the TVP product identity. The latter is evidence for the
    // catalog label only, never for a patch slot or a writable text path.
    internal static (string Engine,string Layout) CoreIdentity(string? description,string? product)
    {
        const string generic="KiriKiri";
        static string? Core(string? value,bool productField)
        {
            if(string.IsNullOrWhiteSpace(value))return generic;
            var text=value.Trim();
            bool Match(string version)
            {
                string marker="KIRIKIRI) "+version+" core";
                if(!productField)
                {
                    int found=text.IndexOf(marker,StringComparison.OrdinalIgnoreCase);
                    if(found<0)return false;
                    int end=found+marker.Length;
                    return end==text.Length||!char.IsLetterOrDigit(text[end])&&text[end]!='_';
                }
                string prefix="TVP("+marker;
                return text.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
                    (text.Length==prefix.Length||text[prefix.Length..].TrimStart().StartsWith('/'));
            }
            return (Match("Z"),Match("2")) switch
            {
                (true,false)=>"KiriKiri Z",
                (false,true)=>"KiriKiri 2",
                (true,true)=>null,
                _=>generic
            };
        }
        string? direct=Core(description,false),brand=Core(product,true);
        if(direct==null||brand==null||direct!=generic&&brand!=generic&&direct!=brand)return (generic,generic);
        return (direct==generic?brand:direct,direct);
    }
    internal static (string Engine,string Layout) CoreFile(string exe)
    {
        var info=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
        return CoreIdentity(info.FileDescription,info.ProductName);
    }
    internal static string Version(string exe)=>CoreFile(exe).Engine;
    internal static string LayoutVersion(string exe)=>CoreFile(exe).Layout;
    internal static bool Detect(string root,string exe) => Loose(root)
        || Folder(Path.Combine(root,"data"))&&Regular(Path.Combine(root,"data","startup.tjs"))&&KiriDrawing.Read(exe)!=null
        || Find(root,"*.xp3").Take(16).Any(f=>Magic(f,KiriArchive.Header))
        || KiriArchive.AttachedOffset(exe)>0;

    // The bounds refer to the original token, never to a re-parsed string.
    // Inline link hints may sit directly beside the clickable label.
    internal sealed record AttributeText(int Position,string Text,string Kind,int TokenStart,int TokenLength,
        int Leading=0,int Trailing=0) : Line(Position,Text,Kind);
    internal static bool AttributeKind(string kind)=>kind is
        "kag-numbered" or "kag-button" or "kag-link-text" or "kag-ptext" or "kag-hint" or "kag-title" or "kag-character";
    // A numbered choice needs several literal text/target pairs. Infer no
    // meaning from a macro's name, or from a solitary textNN attribute.
    static readonly Regex Argument=new("""\G\s+(?<key>[\w]+)\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)'|(?<v>[^\s"']+))""",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static AttributeText[] Choices(string tag,int offset,bool shorthand=false)
    {
        if(!tag.Contains("text",StringComparison.OrdinalIgnoreCase)||!tag.Contains("target",StringComparison.OrdinalIgnoreCase)||tag.Length>16384)return [];
        int i=0;
        while(i<tag.Length&&char.IsWhiteSpace(tag[i]))i++;
        int first=i;
        while(i<tag.Length&&!char.IsWhiteSpace(tag[i]))i++;
        if(first==i||tag[first..i].ToLowerInvariant() is "eval" or "emb" or "if" or "elseif" or "script" or "jump" or "call" or "button")return [];
        var args=new Dictionary<string,Group>(StringComparer.OrdinalIgnoreCase);
        while(i<tag.TrimEnd().Length)
        {
            var a=Argument.Match(tag,i);
            if(!a.Success||!args.TryAdd(a.Groups["key"].Value,a.Groups["v"])||args.Count>128)return [];
            i+=a.Length;
        }
        if(args.ContainsKey("cond")||args.ContainsKey("exp"))return [];
        List<AttributeText> rows=[];
        foreach(var (name,val) in args)
        {
            if(!name.StartsWith("text",StringComparison.OrdinalIgnoreCase))continue;
            var suffix=name[4..];
            if(suffix.Length is <1 or >2||!suffix.All(char.IsAsciiDigit)||!args.TryGetValue("target"+suffix,out var link)
                ||!link.Value.StartsWith('*')||link.Length<2||link.Value.Any(c=>char.IsWhiteSpace(c)||c is '&' or '%' or '[' or ']')
                ||!LiteralCaption(val.Value)||!RpgTextCatalog.IsText(val.Value)||GameResourcePath.IsFile(val.Value)||GameResourcePath.IsProgram(val.Value))return [];
            rows.Add(new(offset+val.Index,val.Value,"kag-numbered",offset-1,tag.Length+(shorthand?1:2)));
        }
        return rows.Count>=2?rows.ToArray():[];
    }
    static Line? ButtonCaption(string tag,int offset,bool shorthand=false)
    {
        if(!tag.Contains("caption",StringComparison.OrdinalIgnoreCase)&&!tag.Contains("text",StringComparison.OrdinalIgnoreCase)
            &&!tag.Contains("hint",StringComparison.OrdinalIgnoreCase)&&!tag.Contains("title",StringComparison.OrdinalIgnoreCase))return null;
        int i=0;
        while(i<tag.Length && char.IsWhiteSpace(tag[i]))i++;
        int command=i;
        while(i<tag.Length && !char.IsWhiteSpace(tag[i]))i++;
        if(i==command || tag[command..i].ToLowerInvariant() is "eval" or "emb" or "if" or "elseif" or "script")return null;
        string op=tag[command..i].ToLowerInvariant();
        var (field,kind)=op switch
        {
            "ptext"=>("text","kag-ptext"),
            "glink" or "textbutton" when !tag.Contains("caption",StringComparison.OrdinalIgnoreCase)=>("text","kag-link-text"),
            "ch"=>("text","kag-character"),
            "title"=>("name","kag-title"),
            "link"=>("hint","kag-hint"),
            "button" when !tag.Contains("caption",StringComparison.OrdinalIgnoreCase)=>("hint","kag-hint"),
            _=>("caption","kag-button")
        };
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
            if(begin==end)
            {
                if(kind=="kag-ptext" && name==field)return null;
                continue;
            }
            if(name is "x" or "left")x=true;
            if(name is "y" or "top")y=true;
            if(name is "target" or "tar" or "exp" or "onclick" || (kind=="kag-hint" || op is "glink" or "textbutton") && name=="storage")action=true;
            if(name=="fusioncapface")return null;
            if(name!=field)continue;
            // A quoted ptext can carry its own alignment. Only the printable
            // inner span is a translation key. Keep both margins in the command.
            int left=begin,right=end;
            if(kind=="kag-ptext" && quote!='\0')
            {
                while(begin<end && tag[begin] is ' ' or '\u3000')begin++;
                while(end>begin && tag[end-1] is ' ' or '\u3000')end--;
                if(end==begin || right-left>512)return null;
            }
            var value=tag[begin..end];
            if(label!=null || !LiteralCaption(value) || !RpgTextCatalog.IsText(value))return null;
            if((kind is "kag-title" or "kag-hint" or "kag-character" or "kag-ptext" || op is "glink" or "textbutton") &&
                (GameResourcePath.IsFile(value)||GameResourcePath.IsProgram(value)||value.Contains("://",StringComparison.Ordinal)))return null;
            label=new AttributeText(offset+begin,value,kind,offset-1,tag.Length+(shorthand?1:2),begin-left,right-end);
        }
        return kind switch
        {
            "kag-title" or "kag-character"=>label,
            "kag-hint" or "kag-link-text" when action=>label,
            "kag-ptext" when x&&y=>label,
            "kag-button" when x&&y&&action=>label,
            _=>null
        };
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
    // A script manual can append a raw TJS example after an unconditional
    // jump. Require an entire balanced control block, never infer this from
    // indentation, a single English sentence or the name of a script.
    static bool IsScriptExample(string[] rows,int first,out int end)
    {
        end=first;
        int braces=0,parens=0;
        bool body=false,statement=false,expression=false;
        for(int i=first;i<rows.Length&&i-first<256;i++)
        {
            string s=rows[i].Trim();
            if(s.Length==0||s.StartsWith("//",StringComparison.Ordinal)||s.StartsWith(';'))continue;
            if(s.Length>2048||s[0] is '*' or '@' or '['||s.Contains('[')||s.Contains(']'))return false;
            if(parens==0&&braces==0)
            {
                if(s=="{"&&expression){}
                else if(!Regex.IsMatch(s,i==first?@"^if\s*\(" : @"^(?:else\s+if|elsif|else)\s*(?:\(|\{|$)",
                    RegexOptions.CultureInvariant|RegexOptions.NonBacktracking))return false;
            }
            if(!body&&(s.Contains("&&")||s.Contains("||")||s.Contains("==")||s.Contains("!=")||s.Contains('>')||s.Contains('<')))expression=true;
            char quote='\0';
            for(int j=0;j<s.Length;j++)
            {
                char c=s[j];
                if(quote!='\0'){if(c=='\\')j++;else if(c==quote)quote='\0';continue;}
                if(c=='/'&&j+1<s.Length&&s[j+1]=='/')break;
                if(c is '\'' or '"'){quote=c;continue;}
                if(c=='(')parens++;
                if(c==')'&&--parens<0)return false;
                if(c=='{'){if(parens!=0)return false;braces++;body=true;}
                if(c=='}'&&--braces<0)return false;
                if(c==';'&&braces>0&&s.AsSpan(0,j).TrimEnd().EndsWith(")",StringComparison.Ordinal))statement=true;
            }
            if(quote!='\0')return false;
            if(body&&braces==0&&parens==0&&s=="}")
            {
                end=i;
                if(i+1>=rows.Length||!rows[i+1].TrimStart().StartsWith("els",StringComparison.Ordinal))
                    return statement&&expression;
            }
        }
        return false;
    }
    private static readonly Regex PureJump=new(
        """^(?:\[jump\s+target=\*[\w.-]+\]|@jump\s+target=\*[\w.-]+)$""",
        RegexOptions.IgnoreCase|RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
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
        var rows=body.Split('\n');
        bool dialogs=body.Contains(".askYesNoLayer",StringComparison.Ordinal);
        bool afterJump=false;
        for(int row=0;row<rows.Length;row++)
        {
            string raw=rows[row];
            int origin=offset;offset+=raw.Length+1;
            string line=raw.TrimEnd('\r');
            var trim=line.TrimStart();
            if(trim.Length==0||trim[0]==';')continue;
            if(afterJump&&block==null&&trim.StartsWith("if",StringComparison.Ordinal)&&IsScriptExample(rows,row,out int end))
            {
                while(row<end)offset+=rows[++row].Length+1;
                afterJump=false;
                continue;
            }
            afterJump=block==null&&!choice&&PureJump.IsMatch(trim.TrimEnd());
            if(trim[0]=='*')continue;
            if(dialogs && block==null && !choice && (trim.TrimEnd().Equals("@iscript",StringComparison.OrdinalIgnoreCase)
                || trim.TrimEnd().Equals("[iscript]",StringComparison.OrdinalIgnoreCase)))
            {
                foreach(var question in KiriDialogText.Block(rows,row+1,offset))yield return question;
            }
            if(trim[0]=='@')
            {
                var command=trim[1..];
                bool outer=block==null;Tag(command);
                if(outer&&block==null)
                {
                    int at=origin+line.Length-trim.Length+1;
                    if(ButtonCaption(command,at,true) is {} caption)yield return caption;
                    else foreach(var option in Choices(command,at,true))yield return option;
                }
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
                    else foreach(var option in Choices(tag,origin+start))yield return option;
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
        return CoreIdentity(info.FileDescription,info.ProductName).Layout switch
        {
            "KiriKiri Z"=>true,
            "KiriKiri 2"=>info.FileMajorPart==2 && info.FileMinorPart>=20,
            _=>false
        };
    }
    internal static void Read(string root,ScenarioCatalog scan,string exe,Action<string,string,string,byte[],Line[]>? script=null,
        Action<byte[]>? inspectLoader=null,KiriPatchLayout? layout=null)
    {
        if(script==null&&inspectLoader==null&&layout==null&&KiriDrawing.Read(exe,scan)!=null)return;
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
        var auxiliary=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names=new KiriNameWindow();
        var bars=new Dictionary<string,Line[]>(StringComparer.OrdinalIgnoreCase);
        KiriNameWindow.Layer? nameLayer=null;
        void Parse(string file,string name,byte[] bytes)
        {
            var body=Decode(bytes,out string encoding,true);
            var parsed=Lines(body);
            bool extra=auxiliary.Contains(name);
            var labels=extra?null:KiriDisplayLabels.Scan(body);
            var bar=bars.GetValueOrDefault(name)??[];
            if(labels==null)parsed=parsed.Where(x=>x.Kind==KiriDialogText.Kind).Concat(bar.OfType<KiriDisplayLabels.Source>());
            else if(labels.Values.Length!=0)parsed=parsed.Concat(labels.Values);
            if(!extra&&nameLayer!=null)parsed=parsed.Concat(names.Sources(body));
            var lines=parsed.Take(100001).ToArray();
            if(labels?.Values.Length>0||nameLayer!=null||bar.Length>0)Array.Sort(lines,(a,b)=>a.Position.CompareTo(b.Position));
            if(lines.Length>100000)throw new InvalidDataException();
            // Parallel confirmation dictionaries are runtime UI, not
            // simultaneously visible text. Their active rows are reported
            // by the view and must not enter the story pretranslation pass.
            scan.Add(file,name,bytes,encoding,labels==null?lines:lines.Where(x=>x.Kind!=KiriDisplayLabels.Prompt));
            // Display expressions have no translatable source of their own.
            if(script!=null && labels?.Uses.Length>0)
                lines=lines.Concat(labels.Uses).OrderBy(x=>x.Position).ToArray();
            // Auxiliary scripts may contain synchronous machine decisions.
            // Their other strings and speaker macros remain out of scope.
            if(script!=null && extra && body.Contains("myYesNoFunc",StringComparison.Ordinal))
            {
                var receipt=KiriDisplayLabels.Scan(body).Uses.Where(x=>x.Category is
                    KiriDisplayLabels.Asking or KiriDisplayLabels.Returned or
                    KiriDisplayLabels.Accepted or KiriDisplayLabels.Answer);
                lines=lines.Concat(receipt).OrderBy(x=>x.Position).ToArray();
            }
            if(script!=null&&bar.Length>0)
                lines=lines.Concat(bar.OfType<KiriDisplayLabels.Site>()).OrderBy(x=>x.Position).ToArray();
            if(script!=null&&nameLayer?.Name==name)
                lines=lines.Append(nameLayer.Site).OrderBy(x=>x.Position).ToArray();
            script?.Invoke(file,name,body,bytes,lines);
        }
        string data=Path.Combine(root,"data");
        if(Loose(root))
        {
            var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string dir in new[]{data,Path.Combine(data,"system")})
            {
                var loader=Path.Combine(dir,"Initialize.tjs");
                try
                {
                    if(!Folder(dir)||!Regular(loader))continue;
                    using var input=File.OpenRead(loader);
                    if(input.Length>1048576)continue;
                    var raw=Bytes(input,input.Length);
                    inspectLoader?.Invoke(raw);
                    KiriDialogText.Folders(data,raw,folders);
                }
                catch(Exception e)when(inspectLoader==null&&Recoverable(e)){continue;}
            }
            foreach(string f in Find(Path.Combine(data,"scenario"),"*.ks",true))
                scan.Try(f,()=>{
                    using var s=File.OpenRead(f);scan.Reserve(s.Length);
                    Collect(f,Path.GetRelativePath(data,f).Replace('\\','/'),Bytes(s,s.Length));
                });
            if(sources.TryGetValue("scenario/first.ks",out var entry))
            {
                foreach(var member in KiriDialogText.Auxiliary(data,folders,entry.Data,sources.Keys,names,bars))
                {
                    scan.Reserve(member.Raw.Length);
                    auxiliary.Add(member.Name);
                    Collect(member.Path,member.Name,member.Raw);
                }
                nameLayer=names.Selected;
                if(script!=null&&nameLayer!=null&&!auxiliary.Contains(nameLayer.Name))
                {
                    scan.Reserve(nameLayer.Raw.Length);
                    auxiliary.Add(nameLayer.Name);
                    Collect(nameLayer.File,nameLayer.Name,nameLayer.Raw);
                }
            }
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
        if(!AllowStatic(game) || !Detect(root,game.ExePath) || HasRecord(game))
            throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        var scripts=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var layout=new KiriPatchLayout();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicate=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool zLayout=game.Engine=="KiriKiri Z"&&LayoutVersion(game.ExePath)=="KiriKiri Z";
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
                if(row is KiriDisplayLabels.Source or KiriDisplayLabels.Site)continue;
                if(!saved.TryGetValue(row.Text,out var t) || string.IsNullOrWhiteSpace(t) || t==row.Text || t.Length>6000 ||
                    t.TrimStart()[0] is ';' or '*' or '@' or '&' or '%' || t.Any(c=>c is '[' or ']' or '\u2028' or '\u2029' || char.IsControl(c)))continue;
                int start=row.Position-(row is AttributeText attr ? attr.Leading : 0);
                string? rendered=row.Kind==KiriDialogText.Kind ? (KiriDialogText.Valid(t)?t:null)
                    : AttributeKind(row.Kind) ? RenderCaption(t,body[start-1])
                    : zLayout ? DisplayRuns(t) : t;
                if(rendered==null)continue;
                buffer.Append(body,pos,row.Position-pos).Append(rendered);
                pos=row.Position+row.Text.Length;
                if(zLayout && row.Kind=="kag-button")
                {
                    char delimiter=body[row.Position-1];
                    if(delimiter is '"' or '\''){buffer.Append(delimiter);pos++;}
                    buffer.Append(" fusioncapface=").Append((char)('0'+CaptionFace(t)));
                    hasButtons=true;
                }
                if(buffer.Length>Limit/2)throw new InvalidDataException();
            }
            bool macro=zLayout && body.Contains("mp.caption",StringComparison.OrdinalIgnoreCase)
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
