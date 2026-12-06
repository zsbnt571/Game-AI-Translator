using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using W = System.Windows;

namespace ScreenshotTranslationUiTester;

// Use the public translator's ordinary input control and correlate the service response to its request. An isolated
// browser profile keeps sign-in state and saved credentials out of translation.
internal static class BingTranslationPage
{
    private static readonly Lazy<Task<Dispatcher>> Browser = new(StartDispatcher);
    private static readonly SemaphoreSlim Slots = new(2);
    // Only the browser dispatcher touches this pool.
    private static readonly List<Page> Idle = [];
    private static Task<Dispatcher> StartDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Fusion Bing Translator" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    internal static async Task<string> TranslateAsync(string text, string source, string target, CancellationToken token)
    {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var dispatcher = await Browser.Value.ConfigureAwait(false);
            return await dispatcher.InvokeAsync(async () =>
            {
                Page page;
                if (Idle.Count == 0) page = new Page();
                else { page = Idle[^1]; Idle.RemoveAt(Idle.Count - 1); page.EndIdle(); }
                try
                {
                    var result = await page.Translate(text, source, target, token);
                    page.BeginIdle();
                    return result;
                }
                catch { page.Dispose(); throw; }
            }).Task.Unwrap().ConfigureAwait(false);
        }
        finally { Slots.Release(); }
    }

    private sealed class Page : IDisposable
    {
        private readonly WebView2 web = new();
        private string? preparedUrl, lastSource, lastResult;
        private readonly W.Window window;
        private readonly DispatcherTimer idleTimer = new() { Interval = TimeSpan.FromMinutes(1) };
        internal void BeginIdle() { Idle.Add(this); idleTimer.Start(); }
        internal void EndIdle() => idleTimer.Stop();
        internal Page()
        {
            window = new W.Window { Content = web, Width = 860, Height = 640, Left = -32000, Top = -32000,
                ShowActivated = false, ShowInTaskbar = false, Focusable = false, WindowStyle = W.WindowStyle.None };
            idleTimer.Tick += (_, _) => { EndIdle(); if (Idle.Remove(this)) Dispose(); };
            window.Show();
        }
        public void Dispose() { try { web.Dispose(); } finally { window.Close(); } }
        internal async Task<string> Translate(string text, string source, string target, CancellationToken token)
        {
            if (web.CoreWebView2 == null)
            {
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppDataPaths.CacheRoot, "bing-translator")).WaitAsync(token);
                await web.EnsureCoreWebView2Async(env).WaitAsync(token);
                var browser = web.CoreWebView2;
                browser.Settings.AreHostObjectsAllowed = false;
                browser.Settings.IsWebMessageEnabled = false;
                browser.Settings.IsGeneralAutofillEnabled = false;
                browser.Settings.IsPasswordAutosaveEnabled = false;
                browser.NewWindowRequested += (_, e) => e.Handled = true;
                browser.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                browser.DownloadStarting += (_, e) => e.Cancel = true;
                browser.NavigationStarting += (_, e) =>
                {
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                        !(uri.Host == "bing.com" || uri.Host.EndsWith(".bing.com", StringComparison.OrdinalIgnoreCase)) ||
                        !uri.AbsolutePath.TrimEnd('/').Equals("/translator", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
                };
            }
            var url = "https://www.bing.com/translator?from=" + Uri.EscapeDataString(source) + "&to=" + Uri.EscapeDataString(target);
            if (preparedUrl == url && text == lastSource && lastResult != null) return lastResult;
            var result = await ReadForm(web.CoreWebView2, url, text, source, target, token, preparedUrl == url);
            preparedUrl = url;
            lastSource = text;
            lastResult = result;
            return result;
        }
    }

    internal static async Task<string> ReadForm(CoreWebView2 core, string url, string text, string source, string target,
        CancellationToken token, bool prepared = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(14));
        var ct = limit.Token;
        string stage = "navigation";
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new Uri(url);
        var active = new HashSet<string>(StringComparer.Ordinal);
        void Navigation(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess && e.HttpStatusCode < 400) loaded.TrySetResult();
            else loaded.TrySetException(new IOException($"Bing Translator · navigation · {e.WebErrorStatus} {e.HttpStatusCode}"));
        }
        // Observe the same-origin translation transaction. Browser account data and other requests
        // never enter diagnostics or the translation cache.
        var sent = core.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        var response = core.GetDevToolsProtocolEventReceiver("Network.responseReceived");
        var finished = core.GetDevToolsProtocolEventReceiver("Network.loadingFinished");
        var failed = core.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
        void OnSent(object? _, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            var request = root.GetProperty("request");
            if (request.GetProperty("method").GetString() != "POST" ||
                !Uri.TryCreate(request.GetProperty("url").GetString(), UriKind.Absolute, out var uri) ||
                uri.GetLeftPart(UriPartial.Authority) != endpoint.GetLeftPart(UriPartial.Authority) ||
                !uri.AbsolutePath.Contains("translate", StringComparison.OrdinalIgnoreCase) ||
                !request.TryGetProperty("postData", out var post)) return;
            var fields = System.Web.HttpUtility.ParseQueryString(post.GetString() ?? "");
            if (fields["text"]?.ReplaceLineEndings("\n") != text.ReplaceLineEndings("\n") || !string.Equals(fields["to"], target, StringComparison.OrdinalIgnoreCase)) return;
            active.Add(root.GetProperty("requestId").GetString()!);
            stage = "response";
        }
        void OnResponse(object? _, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            if (!active.Contains(root.GetProperty("requestId").GetString()!)) return;
            int status = (int)root.GetProperty("response").GetProperty("status").GetDouble();
            if (status >= 400) result.TrySetException(new TranslationHttpException(status,$"Bing Translator · HTTP {status}"));
        }
        async void OnFinished(object? _, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            try
            {
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                string id = doc.RootElement.GetProperty("requestId").GetString()!;
                if (!active.Remove(id) || result.Task.IsCompleted) return;
                string data = await core.CallDevToolsProtocolMethodAsync("Network.getResponseBody", JsonSerializer.Serialize(new { requestId = id })).WaitAsync(ct);
                using var envelope = JsonDocument.Parse(data);
                var root = envelope.RootElement;
                var body = root.GetProperty("body").GetString() ?? "";
                if (root.GetProperty("base64Encoded").GetBoolean()) body = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body));
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var item in json.RootElement.EnumerateArray())
                        if (item.TryGetProperty("translations",out var translations) && translations.ValueKind == JsonValueKind.Array)
                            foreach (var row in translations.EnumerateArray())
                                if (row.TryGetProperty("to",out var to) && string.Equals(to.GetString(), target, StringComparison.OrdinalIgnoreCase) &&
                                    row.TryGetProperty("text",out var value) && value.ValueKind == JsonValueKind.String)
                                {
                                    string answer = value.GetString()!.Trim();
                                    if (answer.Length > 0 && (text.All(c => char.IsWhiteSpace(c) || c is '.' or '…') ||
                                        answer.Any(c => !char.IsWhiteSpace(c) && c is not ('.' or '…')))) result.TrySetResult(answer);
                                    return;
                                }
                result.TrySetException(new InvalidDataException("Bing Translator · invalid response"));
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }
        void OnFailed(object? _, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            if (active.Remove(doc.RootElement.GetProperty("requestId").GetString()!)) result.TrySetException(new IOException("Bing Translator · response interrupted"));
        }
        sent.DevToolsProtocolEventReceived += OnSent;
        response.DevToolsProtocolEventReceived += OnResponse;
        finished.DevToolsProtocolEventReceived += OnFinished;
        failed.DevToolsProtocolEventReceived += OnFailed;
        core.NavigationCompleted += Navigation;
        try
        {
            if (!prepared)
            {
                await core.CallDevToolsProtocolMethodAsync("Network.enable","{}").WaitAsync(ct);
                core.Navigate(url);
                await loaded.Task.WaitAsync(ct);
            }
            stage = "input";
            string setup = """
                (p => {
                    const input = document.querySelector('#tta_input_ta');
                    const from = document.querySelector('#tta_srcsl'), to = document.querySelector('#tta_tgtsl');
                    if (!input || !from || !to) return 'wait';
                    for (const [box, code] of [[from,p.source],[to,p.target]]) {
                        const opt = [...box.options].find(x => x.value.toLowerCase() === code.toLowerCase());
                        if (!opt) return 'language';
                        if (box.value !== opt.value) { box.value=opt.value; box.dispatchEvent(new Event('change',{bubbles:true})); }
                    }
                    if ('value' in input) input.value=p.text; else input.innerText=p.text;
                    input.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:p.text}));
                    input.dispatchEvent(new KeyboardEvent('keyup',{bubbles:true}));
                    return 'submitted';
                })
                """ + "(" + JsonSerializer.Serialize(new { text, source, target }) + ")";
            if (!prepared) await Task.Delay(2000,ct); // Navigation can finish before the public form installs its input handler.
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                string? state = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(setup).WaitAsync(ct));
                if (state == "submitted") break;
                if (state == "language") throw new InvalidOperationException(UiLanguage.Text("此服务不支持所选语言。"));
                await Task.Delay(100,ct);
            }
            if (stage == "input") stage = "submission";
            return await result.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new TranslationTimeoutException($"Bing Translator · {stage} · " + UiLanguage.Text("翻译请求超时。"), ex); }
        finally
        {
            core.NavigationCompleted -= Navigation;
            sent.DevToolsProtocolEventReceived -= OnSent;
            response.DevToolsProtocolEventReceived -= OnResponse;
            finished.DevToolsProtocolEventReceived -= OnFinished;
            failed.DevToolsProtocolEventReceived -= OnFailed;
        }
    }
}
