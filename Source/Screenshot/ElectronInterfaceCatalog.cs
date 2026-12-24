using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Display-only supplement after structured dialogue detection. Do not use UI
// labels to identify an engine or interpret arbitrary object values as text.
internal static partial class ElectronInterfaceCatalog
{
    private static readonly Regex Space=new(@"[ \t\r\n\f]+");
    private static readonly Regex Machine=new(
        @"[\\/<>{}\[\]_$=`|#]|(?:https?|file|data|blob|mailto|javascript):|[\w.-]+\.[a-z][\w-]*\b|%[0-9a-f]{2}"+
        @"|(?-i:\bexport\s+(?:default|class|async|function|let|const|var)\b)|^[a-z0-9]+(?:-[a-z0-9]+)+$|^[a-z]+\d[\w.-]*$|^\d+[a-z]+$|^[a-f0-9]{12,}$"+
        @"|\b(?:function|return|const|var|let|import|throw)\s+\w|\w\w*\([^)]*\)|&&|\+\+|--|::|;[ \t]*$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Identifier=new(@"^[a-z]+[A-Z][a-zA-Z0-9]*$");
    private static string? Label(string? raw)
    {
        if(raw is not {Length:>=2 and <=6000}||raw.Contains('\0'))return null;
        string s=Space.Replace(raw.Trim()," ");
        return RpgTextCatalog.IsText(s)&&!Machine.IsMatch(s)&&!Identifier.IsMatch(s)&&!s.Any(char.IsControl)?s:null;
    }
    private static readonly HashSet<string> Fields=new(StringComparer.OrdinalIgnoreCase)
    {
        "title","subtitle","headerTitle","heading","caption","label","description","hint","tooltip",
        "placeholder","buttonText","summary","notice","prompt","tagline","slogan","pitch","cta",
        "perksTitle","sub","preview","lastIncoming","contact","album","lockDate"
    };
    private static readonly HashSet<string> Containers=new(StringComparer.OrdinalIgnoreCase)
    {
        "ui","screen","screens","page","pages","buttons","menu","items","links","brand","studio",
        "assistant","ageGate","apps","promo","promotions","perks","credits","banner","dialog","modal",
        "notification","notifications","options","tabs","sections","cards","chapters","chapterSummaries"
    };
    internal static IEnumerable<string> Data(JsonElement node,string scope="")
    {
        if(node.ValueKind==JsonValueKind.Array)
        {
            foreach(var item in node.EnumerateArray())
                foreach(var value in Data(item,scope))yield return value;
            yield break;
        }
        if(node.ValueKind!=JsonValueKind.Object)yield break;
        if(node.TryGetProperty("type",out var type)&&type.ValueKind==JsonValueKind.String&&
            type.GetString() is "asset" or "internal" or "script" or "command" or "resource")yield break;
        foreach(var field in node.EnumerateObject())
        {
            string name=field.Name;
            if(field.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                if(name is "assets" or "media" or "files" or "scripts" or "paths" or "resources" or "dependencies" or "commands")continue;
                foreach(var value in Data(field.Value,name))yield return value;
            }
            else if(field.Value.ValueKind==JsonValueKind.String&&
                (Fields.Contains(name)||(Containers.Contains(scope)&&name is ("text" or "name" or "sender" or "handle")))&&
                Label(field.Value.GetString()) is {} text)yield return text;
        }
    }

    // Only collect complete static JS literals. Skip comments, expressions,
    // and regex literals. This reader never loads or evaluates a bundle.
    internal static IEnumerable<string> Script(string js,CancellationToken token,Bindings? bindings=null)
    {
        char last='\0';
        for(int i=0;i<js.Length;i++)
        {
            if((i&8191)==0)token.ThrowIfCancellationRequested();
            char c=js[i];
            if(char.IsWhiteSpace(c))continue;
            if(c=='/'&&i+1<js.Length)
            {
                if(js[i+1]=='/') { i=js.IndexOfAny(['\n','\r'],i+2);if(i<0)yield break;continue; }
                if(js[i+1]=='*') { i=js.IndexOf("*/",i+2,StringComparison.Ordinal);if(i<0)yield break;i++;continue; }
                if(last=='\0'||"=(:,[!&|?;{>".Contains(last))
                {
                    bool group=false;
                    while(++i<js.Length)
                    {
                        if(js[i]=='\\')i++;
                        else if(js[i]=='[')group=true;
                        else if(js[i]==']')group=false;
                        else if(js[i]=='/'&&!group||js[i] is '\n' or '\r')break;
                    }
                    last='/';continue;
                }
            }
            last=c;
            if(c is not ('\'' or '"' or '`'))continue;
            int start=i+1;
            bool dynamic=false,markup=false;
            while(++i<js.Length&&js[i]!=c)
            {
                if(js[i]=='\\'){i++;continue;}
                if(js[i]=='<')markup=true;
                if(c=='`'&&js[i]=='$'&&i+1<js.Length&&js[i+1]=='{')dynamic=true;
            }
            if(i>=js.Length)continue;
            if(dynamic)
            {
                if(!markup && bindings!=null && js.AsSpan(start,i-start).StartsWith("${",StringComparison.Ordinal))
                {
                    if(bindings.ListProgress(js,start) is {} progress)yield return progress;
                    if(js.AsSpan(start,i-start).Contains("??",StringComparison.Ordinal))
                        foreach(var notice in bindings.Notices(js,start))yield return notice;
                }
                if(!markup && i-start is >=4 and <=480 && bindings!=null &&
                    DisplayProperty(js,start-1,i+1) && bindings.Resolve(js,start,i) is {} sample)
                    yield return sample;
                continue;
            }
            if(markup)
            {
                foreach(var label in Html(Unescape(js[start..i])))yield return label;
            }
            else if(i-start is >=2 and <=6000&&DisplayProperty(js,start-1,i+1)&&
                Label(Unescape(js[start..i])) is {} caption)yield return caption;
        }
    }
    // Compiled UI components also pass captions as object properties. Require
    // a complete property value, not a prefix of a computed JS expression.
    private static bool DisplayProperty(string js,int opening,int after)
    {
        int i=opening-1;
        while(i>=0&&char.IsWhiteSpace(js[i]))i--;
        if(i<0)return false;
        if(js[i]=='?')
        {
            // A compiled state caption (e.g. unread) may also occur as a
            // visible badge. Do not treat arbitrary conditional strings as UI.
            var prefix=js[Math.Max(0,i-90)..i];
            return StateCaption.IsMatch(prefix)&&AbsentBranch.IsMatch(js[after..Math.Min(js.Length,after+32)]);
        }
        if(js[i--]!=':')return false;
        while(i>=0&&char.IsWhiteSpace(js[i]))i--;
        char quote=i>=0&&js[i] is '\'' or '"' ?js[i--]:'\0';
        int end=i+1;
        while(i>=0&&char.IsAsciiLetter(js[i]))i--;
        ReadOnlySpan<char> key=js.AsSpan(i+1,end-i-1);
        if(quote!='\0'&&(i<0||js[i--]!=quote))return false;
        while(i>=0&&char.IsWhiteSpace(js[i]))i--;
        if(i<0||js[i] is not ('{' or ','))return false;
        while(after<js.Length&&char.IsWhiteSpace(js[after]))after++;
        if(after>=js.Length||js[after] is not (',' or '}'))return false;
        if(key is "text" or "lockedNote")
        {
            var context=js[Math.Max(0,i-180)..(i+1)];
            return Item.IsMatch(context);
        }
        if(key is "label" or "backLabel" or "ariaLabel" or "tooltip" or "placeholder" or "buttonText" or "cta" or "perksTitle")
            return true;
        // A standalone title may just be file metadata. Require a related UI field.
        if(key is not "title"||js[after++]!=',')return false;
        while(after<js.Length&&char.IsWhiteSpace(js[after]))after++;
        int from=after;
        while(after<js.Length&&char.IsAsciiLetter(js[after]))after++;
        ReadOnlySpan<char> sibling=js.AsSpan(from,after-from);
        while(after<js.Length&&char.IsWhiteSpace(js[after]))after++;
        return after<js.Length&&js[after]==':'&&sibling is "backLabel" or "subtitle" or "phase";
    }
    private static string Unescape(string s)
    {
        if(!s.Contains('\\'))return s;
        var result=new StringBuilder(s.Length);
        for(int i=0;i<s.Length;i++)
        {
            char c=s[i];
            if(c!='\\'||i+1==s.Length){result.Append(c);continue;}
            c=s[++i];
            if(c is '\r' or '\n'){if(c=='\r'&&i+1<s.Length&&s[i+1]=='\n')i++;continue;}
            int digits=c=='x'?2:c=='u'?4:0;
            if(digits>0&&i+digits<s.Length&&ushort.TryParse(s.AsSpan(i+1,digits),System.Globalization.NumberStyles.HexNumber,null,out var hex))
            {result.Append((char)hex);i+=digits;continue;}
            result.Append(c switch{'t'=>'\t','n'=>'\n','r'=>'\r','f'=>'\f','\\' or '\'' or '"' or '`' or '/'=>c,_=>'\0'});
        }
        return result.ToString();
    }

    private static readonly Regex Attribute=new("""(?:^|\s)([^\s=<>]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""",
        RegexOptions.NonBacktracking);
    internal static IEnumerable<string> Html(string html)
    {
        // Match the renderer's individual text nodes, including the boundaries
        // around inline elements. Never include the markup in a translation key.
        int pos=0;
        while((pos=html.IndexOf('<',pos))>=0)
        {
            if(html.AsSpan(pos).StartsWith("<!--"))
            {
                pos=html.IndexOf("-->",pos+4,StringComparison.Ordinal);
                if(pos<0)yield break;
                pos+=3;
            }
            else
            {
                int begin=++pos;
                if(pos<html.Length&&html[pos]=='/')pos++;
                int start=pos;
                while(pos<html.Length&&(char.IsAsciiLetterOrDigit(html[pos])||html[pos]=='-'))pos++;
                string tag=html[start..pos].ToLowerInvariant();
                if(tag.Length==0&&!(pos<html.Length&&html[pos]=='!'))continue;
                int attr=pos;
                char quote='\0';
                for(;pos<html.Length;pos++)
                {
                    char c=html[pos];
                    if(quote!='\0'){if(c==quote)quote='\0';}
                    else if(c is '\'' or '"')quote=c;
                    else if(c=='>')break;
                }
                if(pos==html.Length)yield break;
                if(begin==start&&tag.Length!=0)
                {
                    if(tag is "script" or "style" or "noscript" or "template" or "pre" or "code" or "svg" or "head" or "select")
                    {
                        pos=html.IndexOf("</"+tag,pos,StringComparison.OrdinalIgnoreCase);
                        if(pos<0)yield break;
                        continue;
                    }
                    foreach(Match m in Attribute.Matches(html[attr..pos]))
                    {
                        string key=m.Groups[1].Value.ToLowerInvariant();
                        if(key is not ("title" or "placeholder" or "aria-label" or "alt"))continue;
                        string raw=m.Groups[2].Value+m.Groups[3].Value+m.Groups[4].Value;
                        if(Label(WebUtility.HtmlDecode(raw)) is {} label)yield return label;
                    }
                    if(tag=="textarea")
                    {
                        pos=html.IndexOf("</textarea",pos,StringComparison.OrdinalIgnoreCase);
                        if(pos<0)yield break;
                        continue;
                    }
                }
                pos++;
            }
            int end=html.IndexOf('<',pos);
            if(end<0)yield break;
            if(end-pos is >=2 and <=6000&&Label(WebUtility.HtmlDecode(html[pos..end])) is {} text)yield return text;
            pos=end;
        }
    }
}
