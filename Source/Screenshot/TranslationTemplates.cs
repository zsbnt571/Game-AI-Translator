using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// A session uses its game/profile sidecar for validated provider templates.
internal sealed class TranslationTemplates
{
    internal sealed record Request(string Text,string[] Codes,string Key);
    private readonly object gate=new();
    private readonly Dictionary<string,string> values=new(StringComparer.Ordinal);
    private readonly Queue<string> order=new();
    private int characters;
    private static readonly Regex Token=new(@"⟦RPG\d+⟧",RegexOptions.Compiled);
    private static readonly Regex Number=new(@"(?<![\p{L}\p{N}_.,:/#%+\-])\d{1,9}(?![\p{L}\p{N}_.,:/%\-])",RegexOptions.Compiled);
    private static readonly Regex Word=new(@"[A-Za-z]{2,}",RegexOptions.Compiled);
    private static readonly Regex LabelValue=new(@"\A(?<label>\p{L}[\p{L}\p{M} _-]{1,63}?)[ \t]*[:：][ \t]*(?<number>[+\-]?\d{1,9}(?:\.\d{1,6})?)(?<suffix>[ \t]*%?)[ \t]*\z",RegexOptions.Compiled|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static readonly Regex Identifier=new(@"\d[./:\-]\d|(?:\p{L}|\#)\d|\d\p{L}",RegexOptions.Compiled);
    internal Func<string,Match> MatchLabel { get; init; } = LabelValue.Match;
    internal static Request Prepare(string text,string[] codes,ApiSettings settings,EmbeddedTextSyntax syntax,Func<string,Match>? matchLabel=null)
    {
        // The whole field must be a label followed by one scalar. Decimal
        // spellings are retained verbatim, while only its label is translated.
        // This key is session-local and includes settings and engine syntax.
        if(settings.PreserveNumbers&&codes.Length==0&&text.Length<=100)
        {
            // A template is optional. Never cache an untemplated reply as a field.
            Match field;
            try { field=matchLabel is null ? LabelValue.Match(text) : matchLabel(text); }
            catch(RegexMatchTimeoutException) { return new(text,codes,""); }
            if(field.Success)
            {
                string fieldText=field.Groups["label"].Value.Trim()+": ⟦RPG0⟧"+field.Groups["suffix"].Value.Trim();
                return new(fieldText,[field.Groups["number"].Value],Key(fieldText,codes,settings,syntax));
            }
        }
        string visible=Token.Replace(text,"");
        if(!settings.PreserveNumbers
            ||Word.Matches(visible).Count<3||Identifier.IsMatch(visible))return new(text,codes,"");
        // Replace only outside existing engine placeholders. Their digits are
        // indices, not quantities, and actual control values are part of the key.
        var all=new List<string>(codes);int count=0;
        string Replace(string part)=>Number.Replace(part,m=>{count++;int index=all.Count;all.Add(m.Value);return "⟦RPG"+index+"⟧";});
        var b=new StringBuilder();int position=0;
        foreach(Match token in Token.Matches(text)){b.Append(Replace(text[position..token.Index]));b.Append(token.Value);position=token.Index+token.Length;}
        b.Append(Replace(text[position..]));
        if(count is <1 or >3)return new(text,codes,"");
        string request=b.ToString();
        if(Regex.IsMatch(Token.Replace(request,""),@"\d"))return new(text,codes,"");
        return new(request,all.ToArray(),Key(request,codes,settings,syntax)+QuantityAgreement.Key(all.Skip(codes.Length),settings.TargetLanguage));
    }
    private static string Key(string request,string[] codes,ApiSettings settings,EmbeddedTextSyntax syntax)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{syntax,request,controls=codes,settings}))));
    internal bool TryGet(string key,out string value){lock(gate)return values.TryGetValue(key,out value!);}
    internal static bool ValidResult(string value)=>!Regex.IsMatch(Token.Replace(value,""),@"\d");
    private string file="";
    internal void Bind(string cachePath)
    {
        lock(gate){
            string target=cachePath+".field-formats-v1.json";
            if(file==target)return;
            file=target;
            if(!File.Exists(file))return;
            try{
                if(new FileInfo(file).Length>4*1024*1024){file="";return;}
                var saved=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(file));
                if(saved==null||saved.Count>512){file="";return;}
                foreach(var (key,text) in saved)
                    if(key.Length is >=64 and <=240 && text is {Length:>0 and <=12000} && ValidResult(text)&&characters+text.Length<=1024*1024)
                    {values[key]=text;order.Enqueue(key);characters+=text.Length;}
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){file="";AppLog.Write("translation-format","read",e);}
        }
    }
    private void Persist(bool reset=false)
    {
        if(file.Length==0)return;
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())));
        using var mutex=new Mutex(false,"Local\\Fusion.FieldFormats."+id);
        bool held=false;
        try
        {
            try{held=mutex.WaitOne(TimeSpan.FromSeconds(2));}catch(AbandonedMutexException){held=true;}
            if(!held)return;
            var merged=new Dictionary<string,string>(values,StringComparer.Ordinal);
            if(!reset&&File.Exists(file)){
                if(new FileInfo(file).Length>4*1024*1024)return;
                var previous=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(file));int size=characters;
                if(previous==null||previous.Count>512)return;
                foreach(var (key,value) in previous){
                    if(merged.Count>=512)break;
                    if(value is {Length:>0 and <=12000}&&key.Length is >=64 and <=240&&size+value.Length<=1024*1024&&merged.TryAdd(key,value))size+=value.Length;
                }
            }
            TranslationStorage.WriteJson(file,merged,4*1024*1024);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){AppLog.Write("translation-format","save",e);}
        finally{if(held)mutex.ReleaseMutex();}
    }
    internal void Remember(string key,string value)
    {
        if(key.Length==0||value.Length>12000)return;
        lock(gate)
        {
            if(values.ContainsKey(key))return;
            while(order.Count>0&&(values.Count>=512||characters+value.Length>1024*1024))
            {string old=order.Dequeue();if(values.Remove(old,out var removed))characters-=removed.Length;}
            values[key]=value;order.Enqueue(key);characters+=value.Length;Persist();
        }
    }
    internal void Clear(){lock(gate){values.Clear();order.Clear();characters=0;Persist(true);}}
}
