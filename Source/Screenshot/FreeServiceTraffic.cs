using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// The same service can be selected in several games and in an offline job.
internal sealed class FreeServiceTraffic
{
    internal static readonly FreeServiceTraffic Shared = new();
    internal enum Lane { Current, Upcoming, Background }
    private sealed record Origin(Lane Lane,Action? Count,ScriptReplyTurn? Turn);
    private static readonly AsyncLocal<Origin?> origin=new();
    internal static Lane CurrentLane => origin.Value?.Lane ?? Lane.Current;
    internal static ScriptReplyTurn? CurrentTurn => origin.Value?.Turn;
    internal static void Sent() => origin.Value?.Count?.Invoke();
    internal static async Task<string> Run(Lane lane, Action? count, Func<Task<string>> provider, ScriptReplyTurn? turn=null)
    {
        var previous=origin.Value;
        origin.Value=new(lane,count,lane==Lane.Current?turn:null);
        try { return await provider().ConfigureAwait(false); } finally { origin.Value=previous; }
    }

    private sealed class Gate
    {
        internal readonly SemaphoreSlim Background=new(1);
        internal DateTime Due,NextBulk;
        internal TimeSpan Delay;
        internal bool RateLimited;
        internal bool Probe;
        internal readonly Queue<bool>[] PageFailures=[new(),new()];
        internal readonly bool[] DisablePages=new bool[2];
        internal int Generation;
    }
    private readonly Gate google=new(),bing=new();
    private readonly Func<DateTime> now;
    internal FreeServiceTraffic(Func<DateTime>? now=null) { this.now=now??(()=>DateTime.UtcNow); }
    private Gate For(bool useBing) => useBing?bing:google;
    internal bool CanMergePage(bool useBing,bool multiline)
    {
        var gate=For(useBing);
        lock(gate)return !gate.DisablePages[multiline?1:0];
    }

    internal void PageResult(bool useBing,bool multiline,bool failed)
    {
        var gate=For(useBing);int kind=multiline?1:0;
        lock(gate){
            if(gate.DisablePages[kind])return;
            var failures=gate.PageFailures[kind];
            failures.Enqueue(failed);if(failures.Count>10)failures.Dequeue();
            if(failures.Count==10&&failures.Count(x=>x)>=5){
                gate.DisablePages[kind]=true;
                AppLog.Write("translation",$"free-page-disabled service={(useBing?"bing":"google")} multiline={multiline} failed={failures.Count(x=>x)}/10");
            }
        }
    }

    internal string Status(TranslationProviderKind provider)
    {
        if(!FreeTranslationProfiles.IsFree(provider))return "";
        bool useBing=provider==TranslationProviderKind.BingTranslator;
        var gate=For(useBing);
        lock(gate) return gate.Delay==TimeSpan.Zero?"":Message(useBing,gate);
    }
    private string Message(bool useBing,Gate gate) => string.Format(UiLanguage.Text("{0} 暂时限流或不可用，约 {1} 分钟后重试。"),
        useBing?"Bing Translator":"Google Translate",Math.Max(1,(int)Math.Ceiling((gate.Due-now()).TotalMinutes)))+
        (!useBing && gate.RateLimited?" "+UiLanguage.Text("可以在方案里换成必应翻译（免费）。"):"");

    internal async Task<string> Send(bool useBing,string text,Func<CancellationToken,Task<string>> send,CancellationToken token)
    {
        var gate=For(useBing);
        bool bulk=CurrentLane!=Lane.Current;
        if(bulk) await gate.Background.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(bulk)
            {
                var wait=gate.NextBulk-now();
                if(wait>TimeSpan.Zero) await Task.Delay(wait,token).ConfigureAwait(false);
            }
            int generation;
            bool probe;
            lock(gate)
            {
                if(gate.Probe || gate.Due>now()) throw new TranslationHttpException(429,Message(useBing,gate));
                probe=gate.Delay!=TimeSpan.Zero;
                if(probe)gate.Probe=true;
                generation=gate.Generation;
            }
            try
            {
                Sent();
                using var max=CancellationTokenSource.CreateLinkedTokenSource(token);
                max.CancelAfter(TimeSpan.FromSeconds(useBing?16:12));
                string output=await send(max.Token).WaitAsync(max.Token).ConfigureAwait(false);
                if(string.IsNullOrWhiteSpace(output) ||
                   text.Any(char.IsLetter) && output.All(c=>char.IsWhiteSpace(c)||c is '.' or '…') ||
                   Regex.IsMatch(output,@"^\s*(?:<!doctype\s+html\b|<html\b|<head\b|<body\b)|<title>[^<]*(?:captcha|verify|verification)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    throw new InvalidDataException(UiLanguage.Text("服务返回了无效译文。"));
                lock(gate)if(probe && generation==gate.Generation){gate.Delay=TimeSpan.Zero;gate.Due=default;gate.Probe=false;}
                return output;
            }
            catch(Exception ex) when(ex is TranslationHttpException {StatusCode:401 or 403 or 408 or 429 or >=500} or
                TranslationTimeoutException or HttpRequestException or IOException or JsonException or InvalidDataException or ProviderEmptyTranslationException ||
                ex is OperationCanceledException && !token.IsCancellationRequested)
            {
                lock(gate)
                {
                    if(generation==gate.Generation)
                    {
                        gate.Generation++;
                        gate.RateLimited=ex is TranslationHttpException {StatusCode:429};
                        gate.Delay=TimeSpan.FromSeconds(Math.Min(300,Math.Max(15,gate.Delay.TotalSeconds*2)));
                        gate.Due=now()+gate.Delay;
                        gate.Probe=false;
                    }
                    string status=Message(useBing,gate);
                    int code=ex is TranslationHttpException failed?failed.StatusCode:503;
                    string reason=code switch{429=>"rate-limited",401 or 403=>"access-denied",408 or 504=>"timeout",>=500=>"service-unavailable",_=>"request-rejected"};
                    AppLog.Write("translation",$"{status} HTTP {code} {reason} {ex.GetType().Name}");
                    throw new TranslationHttpException(ex is TranslationHttpException http?http.StatusCode:503,status+" "+ex.Message);
                }
            }
            finally { lock(gate) if(probe && generation==gate.Generation)gate.Probe=false; }
        }
        finally { if(bulk){gate.NextBulk=now().AddMilliseconds(180);gate.Background.Release();} }
    }
}
