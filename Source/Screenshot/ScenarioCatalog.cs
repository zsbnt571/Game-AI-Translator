using System.Text;
namespace ScreenshotTranslationUiTester;

// Only explicit, bounded formats. A file name alone never opts a game into write access.
internal sealed class ScenarioCatalog
{
    internal const int Limit = 8 * 1024 * 1024;
    internal const string LegacyTyrano="TyranoScript / NW.js";
    internal const string Screen = "已识别引擎，可使用屏幕翻译。";
    internal const string Plain = "测试接入，仅预译明文资源。游戏内可用屏幕翻译。";
    internal const string Protected = "未识别为明文脚本，已跳过。";
    internal const string Missing = "没有可读取的明文脚本。";
    internal static bool Supports(string engine) => engine is LegacyTyrano or PygameDisplayCatalog.Engine or AirLanguageCatalog.Engine or ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love || engine==CatSceneCatalog.Engine || engine==LcfScenario.Engine || engine=="BGI / Ethornell" || engine=="Artemis" || engine=="SRPG Studio" || KiriScenario.Supports(engine);
    // AGTK publishes these plug-in entry points with the Cocos runtime.
    // No project content or localization patch is opened for identification.
    internal static bool PixelGameMaker(string root)
    {
        string resources=Path.Combine(root,"Resources"),data=Path.Combine(resources,"data"),plugins=Path.Combine(resources,"plugins");
        bool Script(string name,string api)
        {
            string path=Path.Combine(plugins,name);
            if(!Regular(path)||new FileInfo(path).Length is <1 or >262144)return false;
            using var stream=File.OpenRead(path);
            return Encoding.UTF8.GetString(Bytes(stream,stream.Length)).Contains(api,StringComparison.Ordinal);
        }
        try
        {
            return Regular(Path.Combine(root,"libcocos2d.dll"))&&Folder(resources)&&Folder(data)&&Folder(plugins)&&
                Regular(Path.Combine(data,"project.json"))&&Regular(Path.Combine(data,"info.json"))&&
                Script("init.js","Agtk.updatePlugins")&&Script("prepare.js","Agtk.constants");
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    internal static GameInfo? Detect(string exe,string stem,string arch)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        GameInfo Found(string name,string details=Plain) => new(exe,stem,name,arch,details,SupportLevel.Planned,root);
        try
        {
            if(AirLanguageCatalog.Detect(exe))return Found(AirLanguageCatalog.Engine,AirLanguageCatalog.Unsigned(exe)?ExternalLocaleCatalog.Boundary:Plain);
            if(ExternalLocaleCatalog.Detect(root) is {} tables)return Found(tables,ExternalLocaleCatalog.Boundary);
            if(PixelGameMaker(root))return Found("Pixel Game Maker MV",Screen);
            if(SrpgScenario.Detect(root))return Found("SRPG Studio");
            if(ArtemisScenario.Detect(root))
            {
                var game=Found("Artemis");
                return ArtemisScenario.CanLive(game,out var detail)?game with{Support=SupportLevel.Candidate,
                    AdapterId=ArtemisScenario.LiveId,Details="游戏内文字翻译接入（测试）"}:GalRuntime.Offer(game with{Details=detail});
            }
            if(AdventureDetection.Detect(root,exe) is {} title)return Found(title,Supports(title)?Plain:Screen);
            if(BgiScenario.Detect(root))return Found("BGI / Ethornell");
            // Older NW.js exports can retain a KAG startup file but actually
            // run Tyrano in a local web page. Do not offer a KAG file patch.
            if(LegacyTyranoSite(root))return Found(LegacyTyrano);
            if(KiriScenario.Detect(root,exe))
            {
                var game=Found(KiriScenario.Version(exe),KiriScenario.Signed(root)?KiriScenario.SignatureNotice:KiriScenario.Boundary);
                return KiriLivePatch.Candidate(game,out var drawing)?game with{Support=SupportLevel.Candidate,
                    AdapterId=KiriLivePatch.Id,Details="游戏内文字翻译接入（测试）"}:
                    drawing!=null?game with{Details=Plain}:
                    game.Details!=KiriScenario.SignatureNotice&&KiriScenario.OnlyProtectedScenarios(root)
                        ?game with{Details=KiriScenario.ProtectedNotice}:GalRuntime.Offer(game);
            }
            if(PygameDisplayCatalog.Detect(exe))return Found(PygameDisplayCatalog.Engine);
        }
        catch(Exception e) when(Recoverable(e)) { }
        return null;
    }
    private static bool LegacyTyranoSite(string root)
    {
        string package=Path.Combine(root,"package.json"),page=Path.Combine(root,"index.html");
        if(!Regular(Path.Combine(root,"nw.pak"))||!Regular(package)||!Regular(page)||
           !Folder(Path.Combine(root,"tyrano"))||!Folder(Path.Combine(root,"tyrano","plugins"))||
           !Folder(Path.Combine(root,"tyrano","plugins","kag"))||
           !Regular(Path.Combine(root,"tyrano","tyrano.js"))||!Regular(Path.Combine(root,"tyrano","plugins","kag","kag.js"))||
           !Folder(Path.Combine(root,"data"))||!Folder(Path.Combine(root,"data","scenario")))return false;
        try
        {
            using var stream=File.OpenRead(package);
            using var spec=System.Text.Json.JsonDocument.Parse(Bytes(stream,stream.Length,131072));
            if(spec.RootElement.ValueKind!=System.Text.Json.JsonValueKind.Object||
               !spec.RootElement.TryGetProperty("main",out var main)||main.ValueKind!=System.Text.Json.JsonValueKind.String||
               main.GetString() is not ("app://./index.html" or "index.html" or "./index.html"))return false;
            using var html=File.OpenRead(page);
            string body=Decode(Bytes(html,html.Length,1024*1024),out _);
            return body.Contains("tyrano/tyrano.js",StringComparison.OrdinalIgnoreCase)&&
                   body.Contains("tyrano/plugins/kag/kag.js",StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    internal static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or OverflowException or System.Text.Json.JsonException or System.Text.RegularExpressions.RegexMatchTimeoutException;
    internal static bool Regular(string f) => File.Exists(f) && (File.GetAttributes(f)&FileAttributes.ReparsePoint)==0;
    internal static bool Folder(string d) => Directory.Exists(d) && (File.GetAttributes(d)&FileAttributes.ReparsePoint)==0;
    internal static bool Magic(string f, ReadOnlySpan<byte> header)
    {
        if(!Regular(f))return false;
        using var stream=File.OpenRead(f);
        Span<byte> bytes=stackalloc byte[header.Length];
        return stream.ReadAtLeast(bytes,bytes.Length,false)==bytes.Length && bytes.SequenceEqual(header);
    }
    internal static IEnumerable<string> Find(string dir,string pattern,bool recurse=false)
    {
        if(!Folder(dir))yield break;
        var options=new EnumerationOptions { RecurseSubdirectories=recurse, MaxRecursionDepth=8,
            AttributesToSkip=FileAttributes.ReparsePoint, IgnoreInaccessible=false };
        int count=0;
        foreach(var f in Directory.EnumerateFiles(dir,pattern,options))
        {
            if(++count>10000)throw new InvalidDataException();
            yield return f;
        }
    }
    internal static byte[] Bytes(Stream input,long size,int cap=Limit)
    {
        if(size<0 || size>cap || (input.CanSeek && size>input.Length-input.Position)) throw new InvalidDataException();
        byte[] bytes=new byte[(int)size]; input.ReadExactly(bytes); return bytes;
    }
    internal static string Decode(byte[] data,out string encoding,bool allowSjis=false)
    {
        string text;
        if(data.AsSpan().StartsWith(new byte[]{255,254}))
        {
            encoding="utf-16le"; text=new UnicodeEncoding(false,false,true).GetString(data,2,data.Length-2);
        }
        else
        {
            try {encoding="utf-8";text=new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF');}
            catch(DecoderFallbackException) when(allowSjis)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                encoding="cp932"; text=Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(data);
            }
        }
        if(text.Any(c=>char.IsControl(c)&&c is not ('\t' or '\n' or '\r')))throw new InvalidDataException();
        return text;
    }

    sealed class CatalogLimitException:Exception;
    readonly CatalogOrigins origins=new();
    readonly List<CatalogReadIssue> issues=[];
    readonly UnityTextResourceLanguageSelection selection;
    internal CancellationToken Token {get;}
    long bytes;
    int files;
    internal bool Incomplete=>issues.Count!=0 || origins.Truncated;
    internal ScenarioCatalog(CancellationToken token,SourceLanguageMode mode,string preferred)
    {
        Token=token;
        selection=new(mode,preferred);
    }
    internal void Issue(string file,string reason=Protected)
    {
        if(issues.Count<128)issues.Add(new(CatalogIssueKind.Unsupported,file,reason));
    }
    internal void Try(string file, Action action)
    {
        Token.ThrowIfCancellationRequested();
        try { action(); }
        catch(Exception e) when(Recoverable(e)) { Issue(file); }
    }
    internal void Reserve(long size)
    {
        Token.ThrowIfCancellationRequested();
        if(size<0 || size>Limit)throw new InvalidDataException();
        if((bytes+=size)>128L*1024*1024 || files>=10000 || origins.Truncated)throw new CatalogLimitException();
    }
    internal void Add(string file,string member,byte[] data,string encoding,IEnumerable<Line> lines,string? language=null,string? family=null)
    {
        string hash=CatalogOrigins.Hash(data);
        foreach(var row in lines)
        {
            Token.ThrowIfCancellationRequested();
            string value=row.Text.Trim();
            if(!RpgTextCatalog.IsText(value) && !(value.Length==1&&char.IsLetter(value[0])))continue;
            selection.ObserveOrigin=(_,location,text,locale)=>origins.Add(new(text,file,member+"#"+location,hash,row.Kind,encoding,member,locale??""));
            selection.AddValue(family??file+"::"+member,language,value,location:row.Position.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if(origins.Truncated)throw new CatalogLimitException();
        }
        files++;
    }
    internal record Line(int Position,string Text,string Kind);
    internal static RpgTextCatalogResult Read(GameInfo game,CancellationToken token,SourceLanguageMode mode,string preferred)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(game.ExePath))!;
        if(game.Engine==LegacyTyrano && game.AdapterId==null && LegacyTyranoSite(root))
            return NovelWebCatalog.Read(new(root,"NW.js","TyranoScript","","index.html",null,false,Plain),token,preferred);
        var scan=new ScenarioCatalog(token,mode,preferred);
        try
        {
            switch(game.Engine)
            {
                case ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love: ExternalLocaleCatalog.Read(game,scan); break;
                case PygameDisplayCatalog.Engine:PygameDisplayCatalog.Read(game,scan,token);break;
                case AirLanguageCatalog.Engine: AirLanguageCatalog.Read(game,scan);break;
                case "GameMaker": GameMakerEventText.Read(game,scan,preferred); break;
                case CatSceneCatalog.Engine: CatSceneCatalog.Read(root,scan,game); break;
                case LcfScenario.Engine: LcfScenario.Read(root,game,scan); break;
                case "SRPG Studio": SrpgScenario.Read(root,scan); break;
                case "Artemis": ArtemisScenario.Read(root,scan); break;
                case "BGI / Ethornell": BgiScenario.Read(root,scan); break;
                case "KiriKiri" or "KiriKiri 2" or "KiriKiri Z": KiriScenario.Read(root,scan,game.ExePath); break;
            }
        }
        catch(CatalogLimitException){scan.issues.Add(new(CatalogIssueKind.Limited,game.Engine,"达到资源扫描上限，已保留完成部分"));}
        catch(Exception e)when(Recoverable(e)){scan.Issue(game.Engine);}
        token.ThrowIfCancellationRequested();
        if(scan.origins.Items.Length==0)scan.Issue(game.Engine,Missing);
        var result=UnityEmbeddedCatalog.CompleteSelection(scan.selection,new UnityLocalizedTableSelection(mode,preferred),mode,
            scan.files,scan.issues.Select(i=>i.Source+"："+i.Reason),scan.issues.Count==0,scan.issues,preferred);
        var admitted=result.Texts.ToHashSet(StringComparer.Ordinal);
        var origins=scan.origins.Items.Where(o=>admitted.Contains(o.Text)&&(o.Language.Length==0||o.Language==result.SelectedLanguage)).ToArray();
        var standalone=result.StandaloneDialogue;
        if(game.Engine=="Artemis"&&!scan.origins.Truncated)
        {
            var kana=origins.Where(o=>o.Kind==ArtemisScenario.Inline).Select(o=>o.Text).ToHashSet(StringComparer.Ordinal);
            if(kana.Count>0)
            {
                kana.ExceptWith(origins.Where(o=>o.Kind!=ArtemisScenario.Inline&&o.Text.Length==1).Select(o=>o.Text));
                if(kana.Count>0)standalone=kana;
            }
        }
        return result with { Origins=origins, OriginsTruncated=scan.origins.Truncated, StandaloneDialogue=standalone };
    }
}
