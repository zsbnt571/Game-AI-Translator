using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Only literal KAG 3 search paths. For existing patches or unknown builds we
// require a free, registered slot and resolve each language directory separately.
internal static class KiriLivePatch
{
    internal const string Id="kag3-z";
    private const string Overlay="patch.xp3", Payload="kag3-live-1";
    private static readonly ConditionalWeakTable<GameInfo,Plan> prepared=new();
    internal sealed record Plan(string Folder,string Nonce,string[] Sources,KiriDrawing? Drawing=null,string[]? Questions=null,int NativeCount=0,KiriDisplayBindings.Key[]? Labels=null,bool CloseReceipts=false);
    private static string Record(string exe)=>Path.Combine(WebGameAdapter.Storage(exe),"kag-live","install.json");
    internal static bool HasRecord(GameInfo game)=>File.Exists(Record(game.ExePath));
    internal static string? Owned(string exe)=>OwnedGameFiles.CreatedFile(exe,Record(exe),Payload);
    private static bool PatchName(string? name)=>name!=null&&name==Path.GetFileName(name)
        &&KiriPatchLayout.Order(name)>=0;
    internal static bool IsInstalled(GameInfo game)=>PatchName(Owned(game.ExePath));
    internal static string Stamp(GameInfo game)=>string.Join("|",new[]{Record(game.ExePath),Path.Combine(Path.GetDirectoryName(game.ExePath)!,Owned(game.ExePath)??Overlay)}
        .Select(p=>new FileInfo(p) is {Exists:true} f?f.Length+":"+f.LastWriteTimeUtc.Ticks:"-"));

    internal static bool PlainKag(string archive,KiriPatchLayout? layout=null)
    {
        var scan=new ScenarioCatalog(CancellationToken.None,default,"");
        bool first=false,standard=false;
        KiriArchive.Read(archive,scan,(_,raw)=>{
            var body=Decode(raw,out _,true);
            first=body.Contains('[')&&body.Contains(']');
        },inspectLoader:raw=>{
            var text=Decode(raw,out _,true);
            if(layout!=null)
            {
                if(KiriScenario.LegacyPatchLoader(raw))throw new InvalidDataException();
                layout.Inspect(text,true);
            }
            standard=Regex.IsMatch(text,"""(?m)^[ \t]*var\s+kagVersion\s*=\s*["']3\.""")&&
                Regex.IsMatch(text,"""(?m)^[ \t]*useArchiveIfExists\s*\(\s*["']patch\.xp3["']\s*\)""");
        },probeKag:true);
        return first&&standard&&!scan.Incomplete;
    }
    internal static bool Candidate(GameInfo game)=>Candidate(game,out _);
    internal static bool Candidate(GameInfo game,out KiriDrawing? drawing)
    {
        drawing=null;
        if(!KiriScenario.Supports(game.Engine))return false;
        try
        {
            if(KiriScenario.HasRecord(game))return false;
            if(HasRecord(game))return true; // preserve the recovery command for a damaged overlay
            var root=Path.GetDirectoryName(Path.GetFullPath(game.ExePath))!;
            string archive=Path.Combine(root,"data.xp3");
            drawing=KiriDrawing.Read(game.ExePath);
            if(drawing!=null)return drawing.Refreshes;
            if(KiriScenario.Signed(root))return false;
            if(!Regular(archive))return KiriStandaloneKag.Candidate(root,game);
            if(Directory.Exists(Path.Combine(root,"data")))return false;
            var patches=Directory.EnumerateFileSystemEntries(root,"patch*.xp3");
            if(game.Engine=="KiriKiri Z"&&!patches.Any()&&KiriScenario.LayoutVersion(game.ExePath)=="KiriKiri Z")return PlainKag(archive);
            var layout=new KiriPatchLayout();
            foreach(string file in patches)
            {
                if(!Regular(file)||!PatchName(Path.GetFileName(file)))return false;
                layout.Existing(file);
            }
            if(!PlainKag(archive,layout))return false;
            string slot=layout.Next();
            // Both the entry point and the relay must be reachable before
            // executing any game scripts (including language selection).
            layout.Entry(slot,"scenario/first.ks",true);
            layout.Entry(slot,HelperPath,true);
            return true;
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    private static void Stopped(GameInfo game)
    {
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出游戏，再准备或恢复翻译。"));
    }
    internal static void Restore(GameInfo game)
    {
        prepared.Remove(game);
        OwnedGameFiles.Restore(game.ExePath,Record(game.ExePath),()=>Stopped(game));
    }
    internal static Plan Take(GameInfo game)
    {
        if(!prepared.TryGetValue(game,out var plan)||!prepared.Remove(game))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        return plan;
    }
    internal static void Install(GameInfo game)
    {
        Stopped(game);
        string exe=game.ExePath;
        if(HasRecord(game))Restore(game);
        var identity=KiriScenario.CoreFile(exe);
        if(game.AdapterId!=Id||identity.Engine!=game.Engine||!Candidate(game,out var drawing))
            throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        string nonce=Guid.NewGuid().ToString("N");
        string folder=Path.Combine(Path.GetDirectoryName(Record(exe))!,"channel");
        if(drawing!=null)
        {
            prepared.Remove(game);
            prepared.Add(game,new(Path.Combine(folder,nonce),nonce,drawing.Sources,drawing));
            return;
        }
        bool numbered=identity.Layout!="KiriKiri Z"||Directory.EnumerateFileSystemEntries(root,"patch*.xp3").Any();
        var questions=new KiriQuestionTable();
        questions.Native(KiriNativeQuestions.ReadLive(root,exe,out var captions));
        questions.NativeCaptions=captions;
        var (overlay,scripts,sources)=Build(root,exe,numbered,folder,nonce,questions);
        var data=KiriArchive.Build(scripts);
        OwnedGameFiles.Install(exe,Record(exe),Payload,new Dictionary<string,byte[]>{{overlay,data}},
            new HashSet<string>{overlay},()=>Stopped(game));
        prepared.Remove(game);
        prepared.Add(game,new(folder,nonce,sources,Questions:questions.Sources,NativeCount:questions.NativeCount,Labels:questions.Labels.Active,CloseReceipts:questions.Labels.Receipts));
    }
    private const string HelperPath="scenario/"+KiriLiveScript.Helper;
    internal static (string Overlay,Dictionary<string,byte[]> Scripts,string[] Sources) Build(
        string root,string exe,bool numbered,string folder,string nonce,KiriQuestionTable? questions=null)
    {
        var scripts=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var layout=numbered?new KiriPatchLayout():null;
        var relay=new KiriLiveScript(questions);
        bool useNative=questions?.NativeCount>0;
        var scan=new ScenarioCatalog(CancellationToken.None,default,"");
        long total=0;
        void Add(string name,string text)
        {
            var bytes=new UnicodeEncoding(false,false,true).GetBytes("\uFEFF"+text);
            if(bytes.Length>Limit||(total+=bytes.Length)>64*1024*1024||!changed.TryAdd(name,bytes))throw new InvalidDataException();
        }
        KiriScenario.Read(root,scan,exe,(_,name,body,_,rows)=>{
            var leaf=Path.GetFileName(name);
            if(!KiriArchive.SafeName(name)||leaf.Equals(KiriLiveScript.Helper,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            if(!names.Add(leaf))
            {
                if(!numbered)throw new InvalidDataException();
                duplicates.Add(leaf);
            }
            layout?.Inspect(body,false);
            if(useNative&&(body.Contains("fkrNative",StringComparison.Ordinal)||
                body.Contains("askYesNo",StringComparison.Ordinal)))useNative=false;
            var result=relay.Render(name,body,rows,layout?.Starts(name)==true);
            if(result!=body)Add(name,result);
        },layout==null?null:raw=>layout.Inspect(Decode(raw,out _,true),true),layout);
        if(scan.Incomplete||relay.Count==0||!changed.ContainsKey("scenario/first.ks"))
            throw new IOException(UiLanguage.Text("脚本不完整、重名或没有可用译文，未写入。"));
        string overlay=layout?.Next()??Overlay;
        if(!useNative)questions?.DisableNative();
        Add(HelperPath,KiriLiveScript.Channel(folder,nonce,questions?.Any==true,useNative,questions?.NativeCaptions==true,questions?.Labels.Active.Length>0,questions?.Labels.Receipts==true,
            questions?.Labels.Active.Any(q=>q.Prefix=="B")==true,relay.HeldPages));
        foreach(var (name,bytes) in changed)
        {
            string leaf=Path.GetFileName(name);
            string entry=layout?.Entry(overlay,name,!duplicates.Contains(leaf))??leaf.ToLowerInvariant();
            if(!scripts.TryAdd(entry,bytes))throw new InvalidDataException();
        }
        return (overlay,scripts,relay.Sources);
    }
}
