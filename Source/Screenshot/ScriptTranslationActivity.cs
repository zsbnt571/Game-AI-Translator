namespace ScreenshotTranslationUiTester;

// A synchronous script has a separate deadline from the provider. The
// component may store a reply for a later read even if it has already sent
// the original for this read. Neither event proves what the renderer drew.
internal interface IScriptTranslationActivity
{
    Task Activity { get; }
    ScriptReplyTurn? PendingTurn(int epoch,string source)=>null;
    // A synchronous renderer need not block if the next eligible retry
    // cannot occur during this page. This does not cancel a retry or
    // manufacture an identity translation.
    void RetryScheduled(int epoch,string source,DateTime eligibleUtc) { }
    // Only the exact poll which observed this page can release it. A
    // language filter is not a durable translation or a failed attempt.
    void SkipUnsent(int epoch,long page,string source) { }
    // Only a verified exit of the peer process retires its in-memory overlay.
    // A broken pipe by itself cannot prove that the game stopped.
    bool PeerExited=>false;
    static bool Exited(System.Diagnostics.Process? peer)
    {
        try{return peer is {HasExited:true};}
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
}

// An attempt can outlive the synchronous draw. Only a later draw from
// this exact conversation may use its spare local slot. No text, game
// state or connection reference needs to travel with an HTTP request.
internal sealed class ScriptReplyTurn(object owner,int epoch,long number)
{
    private readonly object conversation=owner;
    private readonly int generation=epoch;
    private readonly long page=number;
    private const int Pending=0,Done=1,Expired=2;
    private int state;
    internal void Finish(bool timedOut=false)=>
        Interlocked.CompareExchange(ref state,timedOut?Expired:Done,Pending);
    internal bool CanYieldTo(ScriptReplyTurn? next)=>
        next!=null&&ReferenceEquals(conversation,next.conversation)&&generation==next.generation&&
        page<next.page&&Volatile.Read(ref state)==Expired&&Volatile.Read(ref next.state)==Pending;
}

// Owned by the connection. All calls, including Take and access to Activity,
// run under the same gate as its current request and translation epoch.
internal sealed class ScriptTranslationActivity
{
    internal sealed record Reply(string Source,bool Translated);
    private readonly Queue<Reply> replies=new();
    private TaskCompletionSource notice=NewNotice();
    private static TaskCompletionSource NewNotice()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Activity=>notice.Task;
    internal void Wake()=>notice.TrySetResult();
    internal void Returned(string source,bool translated)
    {
        if(replies.Count>=TranslationLineHistory.Capacity)replies.Dequeue();
        replies.Enqueue(new(source,translated));
        Wake();
    }
    internal void Reset()
    {
        if(notice.Task.IsCompleted)notice=NewNotice();
        replies.Clear();
    }
    internal Reply[] Take()
    {
        var batch=replies.ToArray();
        Reset();
        return batch;
    }
}
