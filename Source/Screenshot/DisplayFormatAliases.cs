using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace ScreenshotTranslationUiTester;

// An alias belongs to the display lookup only. Keep original strings in the
// game, cache, receipts and translation workspaces, including all format marks.
internal sealed class DisplayFormatAliases
{
    private const string Marks="\u200B\u200C\u200D\u2060\uFEFF";
    private readonly ConcurrentDictionary<string,string> owners=new(StringComparer.Ordinal);
    private static bool Ignored(string s,int i)
    {
        if(!Marks.Contains(s[i]))return false;
        // A joiner inside an emoji cluster is part of the displayed symbol.
        if(s[i]=='\u200D'&&i>0&&i+1<s.Length&&
            (char.IsSurrogate(s[i-1])||char.IsSurrogate(s[i+1])||s[i-1]=='\uFE0F'||
             char.GetUnicodeCategory(s,i-1)==UnicodeCategory.OtherSymbol))return false;
        return true;
    }
    internal static string Key(string s)
    {
        if(s.AsSpan().IndexOfAny(Marks)<0)return s;
        var plain=new StringBuilder(s.Length);
        for(int i=0;i<s.Length;i++)if(!Ignored(s,i))plain.Append(s[i]);
        return plain.ToString();
    }
    internal void Add(string source)
    {
        string key=Key(source);
        if(key!=source&&key.Length!=0)
            owners.AddOrUpdate(key,source,(_,old)=>old==source?source:"");
    }
    internal string? Owner(string source,Func<string,bool> exact)
    {
        string key=Key(source);
        if(key.Length==0)return null;
        if(key!=source&&exact(key))return key;
        return owners.TryGetValue(key,out var owner)&&owner.Length!=0&&owner!=source?owner:null;
    }
    internal static string Render(string source,string owner,string value)
    {
        // Keep target-language joiners when the translated text introduced
        // them independently. Never insert marks inside a surrogate or accent.
        string plain=Key(owner)==owner?value:Key(value);
        if(source.AsSpan().IndexOfAny(Marks)<0||plain.Length==0)return plain;
        int[] positions=StringInfo.ParseCombiningCharacters(plain);
        int length=Key(source).Length,seen=0,end=0;
        var text=new StringBuilder();
        for(int i=0;i<source.Length;i++)
        {
            if(!Ignored(source,i)){seen++;continue;}
            int n=(int)Math.Round((double)seen*positions.Length/Math.Max(1,length));
            int at=n>=positions.Length?plain.Length:positions[n];
            text.Append(plain,end,at-end).Append(source[i]);end=at;
        }
        return text.Append(plain,end,plain.Length-end).ToString();
    }
}
