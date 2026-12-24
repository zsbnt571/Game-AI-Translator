using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed class UnrealDiagnosticHistory
{
    internal const string FileName="text-diagnostics-v1.json";
    internal sealed record Entry(string Source,string Class,string Path,string ParentClass,string Stage,string ReadOnlyReason,bool EmbeddedEligible,string VisibleSpeaker="");
    private readonly LinkedList<Entry> order=new();
    private readonly Dictionary<string,LinkedListNode<Entry>> index=new(StringComparer.Ordinal);
    private readonly string file;
    private bool dirty;
    private long lastWrite;
    internal UnrealDiagnosticHistory(string directory)
    {
        file=Path.Combine(directory,FileName);
        try
        {
            AppDataPaths.RejectReparsePoints(file);
            if(new FileInfo(file) is {Exists:true,Length:<=32000000} && JsonSerializer.Deserialize<Entry[]>(File.ReadAllBytes(file)) is {} previous)
                foreach(var row in previous.TakeLast(2000))if(!string.IsNullOrEmpty(row?.Source))Remember(row);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){AppLog.Write("translation","ue-history-read "+ex.GetType().Name);}
        dirty=false;
    }
    internal static Entry[] Visible(SourceDiagnosticSnapshot sample,Func<string,string> scrub) =>
        sample.Entries.Select(row=>new Entry(scrub(row.Source),scrub(row.Class),scrub(row.Path),scrub(row.ParentClass),
            scrub(row.Stage),scrub(row.ReadOnlyReason),row.EmbeddedEligible,scrub(row.VisibleSpeaker))).ToArray();
    private void Remember(Entry row)
    {
        if(index.Remove(row.Source,out var previous))
        {
            dirty|=previous.Value!=row;
            order.Remove(previous);
        }
        else dirty=true;
        index[row.Source]=order.AddLast(row);
        if(order.Count>2000){index.Remove(order.First!.Value.Source);order.RemoveFirst();}
    }
    internal void Observe(Entry[] current)
    {
        foreach(var row in current)Remember(row);
        if(Environment.TickCount64-lastWrite>=3000)Flush();
    }
    internal void Flush()
    {
        if(!dirty)return;
        lastWrite=Environment.TickCount64;
        try
        {
            AppDataPaths.RejectReparsePoints(file);
            TranslationStorage.WriteBytes(file,JsonSerializer.SerializeToUtf8Bytes(order));
            dirty=false;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){AppLog.Write("translation","ue-history-write "+ex.GetType().Name);}
    }
}
