using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class ApiBatchStream
{
    internal sealed class Unsupported : Exception {}
    internal static bool IsOrdinaryReply(string body)
    {
        try
        {
            using var json=JsonDocument.Parse(body);
            return json.RootElement.ValueKind==JsonValueKind.Object &&
                json.RootElement.TryGetProperty("choices",out var choices) &&
                choices.ValueKind==JsonValueKind.Array && choices.GetArrayLength()>0 &&
                choices[0].ValueKind==JsonValueKind.Object &&
                choices[0].TryGetProperty("message",out var message) && message.ValueKind==JsonValueKind.Object;
        }
        catch(JsonException){return false;}
    }
    internal const string FallbackStatus="此服务不支持流式，已改回普通方式。";
    private static readonly ConcurrentDictionary<string,bool> disabled=new(StringComparer.OrdinalIgnoreCase);
    private static string Marker(ApiSettings s)
    {
        var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.TextProfileId+"\\n"+s.ApiUrl.Trim()+"\\n"+s.Model)));
        return Path.Combine(AppDataPaths.Root,"api-capabilities",id+".no-stream");
    }
    internal static bool Disabled(ApiSettings s)=>s.StreamBatches && disabled.GetOrAdd(Marker(s),File.Exists);
    internal static void Remember(ApiSettings s)
    {
        var file=Marker(s);
        disabled[file]=true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            TranslationStorage.WriteBytes(file,"1"u8.ToArray());
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {AppLog.Write("api-stream",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }

    // Retain only complete string properties. A following key or closing brace commits the previous row.
    private sealed class Rows(Action<string,string>? publish)
    {
        internal readonly Dictionary<string,string> Complete=new(StringComparer.Ordinal);
        private JsonReaderState state;
        private byte[] tail=[];
        private string? key, value;
        private bool started, ended, fenced;
        private StringBuilder? prefix=new();
        private int size;
        internal void Feed(string delta)
        {
            if(prefix!=null)
            {
                prefix.Append(delta);
                var head=prefix.ToString().TrimStart();
                if(head.Length==0){prefix.Clear();return;}
                if(head.StartsWith('`'))
                {
                    int line=head.IndexOf('\n');
                    if(line<0 && head.Length<32)return;
                    if(line<0 || !head.StartsWith("```",StringComparison.Ordinal))throw new JsonException();
                    fenced=true;head=head[(line+1)..];
                }
                delta=head;prefix=null;
            }
            if(fenced && ended)return;
            var bytes=Encoding.UTF8.GetBytes(delta);
            size+=bytes.Length;
            if(size>2*1024*1024)throw new InvalidDataException("Streaming response too large.");
            var buffer=new byte[tail.Length+bytes.Length];
            tail.CopyTo(buffer,0);bytes.CopyTo(buffer,tail.Length);
            var reader=new Utf8JsonReader(buffer,false,state);
            while(!(fenced && ended) && reader.Read())
            {
                switch(reader.TokenType)
                {
                    case JsonTokenType.StartObject when !started:
                        started=true;break;
                    case JsonTokenType.PropertyName when started && !ended:
                        Commit();
                        key=reader.GetString();
                        if(key==null || Complete.ContainsKey(key))throw new JsonException();
                        break;
                    case JsonTokenType.String when key!=null && value==null:
                        value=reader.GetString();break;
                    case JsonTokenType.EndObject when started && !ended:
                        Commit();ended=true;break;
                    default:throw new JsonException();
                }
            }
            tail=buffer.AsSpan((int)reader.BytesConsumed).ToArray();
            state=reader.CurrentState;
        }
        private void Commit()
        {
            if(key==null)return;
            if(value==null)throw new JsonException();
            Complete.Add(key,value);
            publish?.Invoke(key,value);
            key=value=null;
        }
    }

    internal static async Task<string> Read(HttpContent content,ApiSettings settings,CancellationToken token)
    {
        await using var input=await content.ReadAsStreamAsync(token);
        using var reader=new StreamReader(input,Encoding.UTF8);
        var rows=new Rows(settings.OnStreamRow);
        JsonElement? usage=null;
        bool first=true, sawFrame=false, ordinaryBody=false;
        try
        {
            while(true)
            {
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);
                if(first)wait.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.FirstByteTimeoutSeconds,10,90)));
                string? line=await reader.ReadLineAsync(wait.Token);
                if(line==null)break;
                if(!line.StartsWith("data:",StringComparison.Ordinal))
                {
                    if(!sawFrame && line.TrimStart().StartsWith('{'))ordinaryBody=true;
                    continue;
                }
                sawFrame=true;
                var data=line[5..].Trim();
                if(data=="[DONE]")break;
                using var frame=JsonDocument.Parse(data);
                var root=frame.RootElement;
                if(root.ValueKind!=JsonValueKind.Object)throw new JsonException();
                if(root.TryGetProperty("error",out _))TranslationProviderError.Check(root,data,settings);
                if(root.TryGetProperty("usage",out var receipt)&&receipt.ValueKind==JsonValueKind.Object)usage=receipt.Clone();
                if(!root.TryGetProperty("choices",out var choices)||choices.ValueKind!=JsonValueKind.Array)
                    throw new JsonException();
                if(choices.GetArrayLength()==0)continue;
                var choice=choices[0];
                if(TranslationService.IsFilteredChoice(choice))throw new ProviderRefusalException("模型拒绝");
                if(choice.TryGetProperty("delta",out var delta))
                {
                    if(delta.TryGetProperty("refusal",out var refusal)&&refusal.ValueKind==JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(refusal.GetString()))throw new ProviderRefusalException("模型拒绝");
                    if(delta.TryGetProperty("content",out var chunk)&&chunk.ValueKind==JsonValueKind.String)
                    {
                        first=false;
                        rows.Feed(chunk.GetString()!);
                    }
                }
            }
        }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is JsonException or IOException or HttpRequestException or OperationCanceledException)
        {
            if(rows.Complete.Count==0 && ex is not JsonException)throw;
        }
        token.ThrowIfCancellationRequested();
        if(!sawFrame && ordinaryBody)throw new Unsupported();
        return JsonSerializer.Serialize(new {choices=new[]{new {message=new {content=JsonSerializer.Serialize(rows.Complete)}}},usage});
    }
}
