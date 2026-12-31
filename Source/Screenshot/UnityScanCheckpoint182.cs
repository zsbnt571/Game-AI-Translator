using System.Text.Json;
namespace ScreenshotTranslationUiTester;

// Replay parser observations, not per-file selected text. Locale families and
// character ambiguity are resolved again across the complete current input set.
internal sealed class UnityScanCheckpoint182
{
    internal sealed record Event(string Kind,string[] Values,bool Flag=false);
    internal sealed record Position(string File,string Container,string Location,string Hash,string Context);
    internal sealed record Item(Event Event,Position Position);
    internal sealed record Chunk(int Version,string Stamp,string Dependencies,int Files,Item[] Items);
    private readonly CatalogScan182? scan=CatalogScan182.Current;
    private readonly Func<Position> position;
    private readonly Action<Position,Event> replay;
    private readonly string dependencies;
    private List<Item>? items;
    private long chars;
    private string path="",stamp="";
    private bool replaying,verifyText;
    private string FileStamp(FileInfo info)=>$"{info.Length}|{info.LastWriteTimeUtc.Ticks}"+
        (verifyText?"|"+CatalogPersistence182.TextDigest(info.FullName):"");
    internal UnityScanCheckpoint182(string dependencies,Func<Position> position,Action<Position,Event> replay)
    {this.dependencies=CatalogPersistence182.ReaderBuild+"|"+dependencies;this.position=position;this.replay=replay;}
    internal void Record(Event e)
    {
        if(replaying||items is null)return;
        chars+=e.Values.Sum(v=>(long)v.Length)+256;
        if(items.Count>=500000||chars>48L*1024*1024){items=null;return;}
        items.Add(new(e,position()));
    }
    internal bool Begin(string file,string phase,out int files,CancellationToken token)
    {
        files=0;items=null;if(scan is null)return false;
        token.ThrowIfCancellationRequested();var info=new FileInfo(file);
        verifyText=phase=="streaming"||phase.StartsWith("rpg-",StringComparison.Ordinal);
        stamp=FileStamp(info);
        path=Path.Combine(scan.Root,"units",CatalogPersistence182.Hash(file.ToUpperInvariant()+"|"+phase)+".json");
        scan.Report(Path.GetFileName(file));
        if(!scan.Force)
        {
            Chunk? chunk=null;
            try{chunk=CatalogPersistence182.Read<Chunk>(path);}catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException){}
            if(chunk is {Version:2}&&chunk.Stamp==stamp&&chunk.Dependencies==dependencies&&chunk.Items is not null)
            {
                replaying=true;
                try{foreach(var item in chunk.Items){token.ThrowIfCancellationRequested();replay(item.Position,item.Event);}}
                finally{replaying=false;}
                files=chunk.Files;scan.Reused++;scan.Completed++;scan.Report(Path.GetFileName(file));return true;
            }
        }
        items=[];chars=0;return false;
    }
    internal void Commit(string file,int files,CancellationToken token)
    {
        if(scan is null)return;token.ThrowIfCancellationRequested();
        var info=new FileInfo(file);
        if(!scan.ComparisonOnly&&items is not null&&!items.Any(i=>i.Event.Kind=="issue"&&i.Event.Values.LastOrDefault() is "Failed" or "Limited" or "Incomplete")&&stamp==FileStamp(info))
            CatalogPersistence182.Write(path,new Chunk(2,stamp,dependencies,files,items.ToArray()));
        items=null;scan.Completed++;scan.Report(Path.GetFileName(file));
    }
    internal static string Dependencies(string root,string types,CancellationToken token)
    {
        var inputs=new List<CatalogPersistence182.Input>();
        foreach(string file in Directory.Exists(Path.Combine(root,"Managed"))?Directory.EnumerateFiles(Path.Combine(root,"Managed"),"*.dll"):[])
        {token.ThrowIfCancellationRequested();var info=new FileInfo(file);inputs.Add(new(file,info.Length,info.LastWriteTimeUtc.Ticks));}
        foreach(string file in new[]{types,Path.Combine(root,"il2cpp_data","Metadata","global-metadata.dat"),Path.Combine(Path.GetDirectoryName(root)!,"GameAssembly.dll")})
        {token.ThrowIfCancellationRequested();if(File.Exists(file)){var info=new FileInfo(file);inputs.Add(new(file,info.Length,info.LastWriteTimeUtc.Ticks));}}
        return "reader182.2|"+CatalogPersistence182.Stamp(inputs);
    }
}
