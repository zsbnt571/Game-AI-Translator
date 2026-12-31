using System.Text.Json;
namespace ScreenshotTranslationUiTester;

// Scope flows to the flight leader only. Followers and local cache hits never touch the HTTP hooks.
internal sealed class TranslationRequestUsage : IDisposable
{
    internal sealed record Totals(long Requests=0,long WithRetries=0,long RepeatedRows=0,long Receipts=0,
        long Input=0,long Output=0,long Cached=0,long RetryTokens=0,long Mixed=0);
    private static readonly object gate=new();
    private static readonly AsyncLocal<TranslationRequestUsage?> active=new();
    private readonly TranslationRequestUsage? prior;
    private readonly string? file;
    private readonly int rows,repeat;
    private int sends,received;
    private TranslationRequestUsage(string? path,bool[] repeated)
    {
        file=path;rows=repeated.Length;repeat=repeated.Count(x=>x);
        prior=active.Value;active.Value=this;
    }
    internal static IDisposable Begin(string? path,bool[] repeated)=>new TranslationRequestUsage(path,repeated);
    public void Dispose()=>active.Value=prior;
    internal static Totals Read(string path)=>File.Exists(path)?JsonSerializer.Deserialize<Totals>(File.ReadAllBytes(path))??new():new();
    private void Add(Func<Totals,Totals> delta)
    {
        if(file==null)return;
        try
        {
            lock(gate)TranslationStorage.WriteBytes(file,JsonSerializer.SerializeToUtf8Bytes(delta(Read(file))));
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {AppLog.Write("translation","usage-write-failed "+e.GetType().Name);}
    }
    internal static void Sent()
    {
        if(active.Value is not {} t||t.file==null)return;
        int n=Interlocked.Increment(ref t.sends)==1?t.repeat:t.rows;
        t.Add(a=>a with{Requests=a.Requests+1,WithRetries=a.WithRetries+(n>0?1:0),
            RepeatedRows=a.RepeatedRows+n,Mixed=a.Mixed+(n>0&&n<t.rows?1:0)});
    }
    internal static void Receipt(long? prompt,long? completion,long cached)
    {
        if(active.Value is not {} t||t.file==null||prompt is not long input||completion is not long output||
            input<0||output<0||cached<0||cached>input)return;
        int sent=Volatile.Read(ref t.sends);
        if(sent==0||Interlocked.Exchange(ref t.received,sent)==sent)return;
        t.Add(a=>a with{Receipts=a.Receipts+1,Input=a.Input+input,Output=a.Output+output,Cached=a.Cached+cached,
            RetryTokens=a.RetryTokens+(sent>1||t.repeat==t.rows?input+output:0)});
    }
    internal static string Summary(string workspace)
    {
        try
        {
            Totals t;
            lock(gate)t=Read(workspace+".usage.json");
            if(t.Requests==0)return "";
            return UiLanguage.FormatTemplate("本游戏翻译请求 {0} 次，其中含重试 {1} 次（重发 {2} 句，混合批次 {3} 次）",t.Requests,t.WithRetries,t.RepeatedRows,t.Mixed)
                +Environment.NewLine+UiLanguage.FormatTemplate("实报 Token 输入 {0}（缓存命中 {1}），输出 {2}，纯重试合计 {3}。缺少用量回执 {4} 次。",t.Input,t.Cached,t.Output,t.RetryTokens,t.Requests-t.Receipts);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return "Token —";}
    }
}
