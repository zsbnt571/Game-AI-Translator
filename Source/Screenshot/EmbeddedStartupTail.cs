using System.Runtime.CompilerServices;

namespace ScreenshotTranslationUiTester;

internal sealed class EmbeddedStartupTail
{
    private static readonly ConditionalWeakTable<IGameDataConnection,EmbeddedStartupTail> sessions=new();
    private readonly Queue<string> remaining=new();
    private readonly Dictionary<string,int> attempts=new(StringComparer.Ordinal);
    private readonly HashSet<string> unconfirmed=new(StringComparer.Ordinal);
    private HashSet<string> displayOnly=new(StringComparer.Ordinal);
    private int singleRows;
    internal int Loaded {get;private set;}
    internal int Pending {get;private set;}
    internal static EmbeddedStartupTail For(IGameDataConnection connection)=>sessions.GetOrCreateValue(connection);
    internal void Set(int loaded,IEnumerable<string> skipped,IEnumerable<string>? deferredDisplay=null)
    {
        lock(remaining){remaining.Clear();attempts.Clear();unconfirmed.Clear();singleRows=0;
            displayOnly=deferredDisplay?.ToHashSet(StringComparer.Ordinal)??new(StringComparer.Ordinal);
            foreach(string source in skipped){remaining.Enqueue(source);displayOnly.Remove(source);}
            foreach(string source in displayOnly)remaining.Enqueue(source);
            Loaded=loaded;Pending=remaining.Count;}
    }
    internal bool IsDisplayOnly(string source){lock(remaining)return displayOnly.Contains(source);}
    internal HashSet<string> Sources(){lock(remaining)return remaining.Concat(unconfirmed).ToHashSet(StringComparer.Ordinal);}
    internal string[] Read(){lock(remaining)return remaining.Take(singleRows>0?1:64).ToArray();}
    internal void Advance(int count)
    {
        lock(remaining)
        {
            singleRows=Math.Max(0,singleRows-count);
            while(count-->0&&remaining.Count>0)attempts.Remove(remaining.Dequeue());
        }
    }
    internal void RetryUnconfirmed(int count)
    {
        lock(remaining)
        {
            if(count>1){singleRows=count;return;}
            if(!remaining.TryDequeue(out var source))return;
            singleRows=Math.Max(0,singleRows-1);
            int attempt=attempts.GetValueOrDefault(source)+1;
            if(attempt>=3)unconfirmed.Add(source);
            else{attempts[source]=attempt;remaining.Enqueue(source);}
        }
    }
    internal static string Feedback(IGameDataConnection connection,string message)
    {
        if(!sessions.TryGetValue(connection,out var tail)||tail.Pending==0)return message;
        var value=UiLanguage.Format($"启动时预读 {tail.Loaded} 句，连上后补送 {tail.Pending} 句");
        return message.Length==0?value:message+" · "+value;
    }
}
