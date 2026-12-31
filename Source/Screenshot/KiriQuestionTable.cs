using System.Globalization;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// A synchronous confirmation can use the last published values, but must
// never block the script, suspend its call stack or replay a click.
internal sealed class KiriQuestionTable
{
    private readonly Dictionary<string,int> keys=new(StringComparer.Ordinal);
    private readonly List<string> values=[];
    internal string[] Sources=>values.ToArray();
    internal bool Any=>values.Count!=0;
    internal readonly KiriDisplayBindings Labels=new();
    internal int NativeCount {get;private set;}
    internal bool NativeCaptions {get;set;}
    // Keep the row numbers stable for other bound questions.
    internal void DisableNative()
    {
        for(int i=0;i<NativeCount;i++)values[i]="";
        NativeCount=0;
        NativeCaptions=false;
    }
    internal void Native(string[] names)
    {
        if(names.Length>8||keys.Count!=0)throw new InvalidDataException();
        foreach(string name in names)
        {
            if(!KiriDialogText.Valid(name)||!keys.TryAdd(name,values.Count))throw new InvalidDataException();
            values.Add(name);
        }
        NativeCount=names.Length;
    }

    internal bool Bind(StringBuilder result,string code,Line item,ref int cursor)
    {
        if(item.Kind!=KiriDialogText.Kind || !KiriDialogText.Valid(item.Text))return false;
        int start=checked(item.Position-1),end=checked(item.Position+item.Text.Length);
        if(start<cursor || end>=code.Length || code[start] is not ('\'' or '"') ||
           code[start]!=code[end] || !code.AsSpan(item.Position,item.Text.Length).SequenceEqual(item.Text))
            throw new InvalidDataException();
        if(!keys.TryGetValue(item.Text,out int index))
        {
            if(values.Count>=256)return false;
            keys.Add(item.Text,index=values.Count);
            values.Add(item.Text);
        }
        // Keep the game's literal as the fallback argument. A translated
        // string never participates in building or evaluating this script.
        result.Append(code,cursor,start-cursor)
            .Append("(typeof global.fkrQuestion == \"undefined\" ? ")
            .Append(code,start,end-start+1).Append(" : global.fkrQuestion(")
            .Append(index.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(code,start,end-start+1).Append("))");
        if(result.Length>Limit/2)throw new InvalidDataException();
        cursor=end+1;
        return true;
    }

    internal static string Payload(string nonce,string[] sources,IReadOnlyDictionary<string,string> translated,bool enabled)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)||sources.Length>256)throw new InvalidDataException();
        var buffer=new StringBuilder(nonce);
        for(int i=0;i<sources.Length;i++)
        {
            // Include a non-empty id even for unavailable entries: Array.load
            // must preserve the exact row owning every question.
            buffer.Append("\r\n").Append(i.ToString(CultureInfo.InvariantCulture)).Append(':');
            if(enabled && translated.TryGetValue(sources[i],out var text) && text!=sources[i] &&
               KiriLiveConnection.SafeText(text) && KiriDialogText.Valid(text))buffer.Append(text);
        }
        return buffer.ToString();
    }

    internal static string Script(string escapedRoot,string nonce)=>$$"""
        global.fkrQuestion = function(index, original) {
            try {
                var state = new Array();
                state.load('{{escapedRoot}}state.txt');
                if (!state.count || state[0] != '{{nonce}}') return original;
                var rows = new Array();
                rows.load('{{escapedRoot}}questions.txt');
                if (index < 0 || index >= 256 || rows.count <= index+1 || rows[0] != '{{nonce}}') return original;
                var row = rows[index+1];
                var prefix = (string index)+':';
                if (row.indexOf(prefix) != 0 || row.length <= prefix.length || row.length > prefix.length+256) return original;
                return row.substr(prefix.length);
            } catch(e) {
                return original;
            }
        };
        """;
}