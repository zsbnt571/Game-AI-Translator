using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class WolfInterpreterRules
{
    internal sealed record Rules(HashSet<string> Prefixes,HashSet<char> SpeakerSeparators);
    private static readonly AsyncLocal<Rules?> active=new();
    private static readonly ConcurrentDictionary<string,(string Stamp,Rules Rules)> cache=new(StringComparer.OrdinalIgnoreCase);
    internal static Rules Read(string exe)
    {
        var rules=new Rules(new(StringComparer.Ordinal),[]);
        using var resources=WolfResources.Open(exe,()=>{});
        var files=resources.Files.Where(f=>f.Path.EndsWith("/BasicData/CommonEvent.dat",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(files.Length!=1)return rules;
        WolfTextCatalog.Read(files[0].Read(),false,()=>{},observeCommon:commands=>
        {
            foreach(var command in commands.Where(c=>c.Code==112))
                foreach(string literal in command.Texts)
                    if(Regex.IsMatch(literal,@"^[/@#!%$＊※][\p{L}_][\p{L}\p{N}_-]{0,48}[\s,，=:：]?$"))
                        rules.Prefixes.Add(literal.TrimEnd(' ',',','，','=',':','：'));
            for(int i=0;i<commands.Count;i++)
            {
                var split=commands[i];
                if(split.Code!=122 || split.Texts.Length==0 || split.Texts[0] is not ("：" or ":") || split.Arguments.Length<2) continue;
                if(commands.Skip(Math.Max(0,i-8)).Take(Math.Min(8,i)).Any(c=>c.Code==112 && c.Texts.Any(t=>t.Contains(split.Texts[0],StringComparison.Ordinal))) &&
                    commands.Skip(i+1).Take(8).Any(c=>c.Code==250 && c.Arguments.Take(3).Contains(split.Arguments[0])))
                    rules.SpeakerSeparators.Add(split.Texts[0][0]);
            }
        });
        return rules;
    }
    // Rendered headers are localized only after the interpreter has used the original key.
    internal static string RenderHeaders(string text,IReadOnlySet<char> separators,IReadOnlyDictionary<string,string> terms,IReadOnlyDictionary<string,string> display)
    {
        if(separators.Count==0)return text;
        return Regex.Replace(text,@"(?m)^(?<space>[ \t]*)(?<name>[\p{L}][\p{L}\p{M}\p{N} ._'’・\-]{0,63}?)(?<sep>[:：])(?=[ \t]*\r?$)",m=>{
            string key=m.Groups["name"].Value.TrimEnd();char sep=m.Groups["sep"].Value[0];
            if(!separators.Contains(sep))return m.Value;
            string? value=terms.GetValueOrDefault(key)??display.GetValueOrDefault(key);
            if(string.IsNullOrWhiteSpace(value)||value.IndexOfAny(['\\','/','\r','\n',':','：'])>=0)return m.Value;
            return m.Groups["space"].Value+value+sep;
        });
    }
    internal static IReadOnlySet<char> ActiveSeparators => active.Value?.SpeakerSeparators ?? new HashSet<char>();
    internal static bool Protects(string line)
    {
        var rules=active.Value;
        if(rules is null)return false;
        line=line.Trim();
        if(line.Length==0)return false;
        if(!char.IsLetterOrDigit(line[0]))
        {
            var key=Regex.Match(line,@"^[/@#!%$＊※][\p{L}_][\p{L}\p{N}_-]*").Value;
            if(key.Length>0 && rules.Prefixes.Contains(key))return true;
        }
        var header=Regex.Match(line,@"^[\p{L}][\p{L}\p{M}\p{N} _.'’・\-]{0,64}(?<sep>[:：])\s*(?:[0-9０-９]+(?:[,，][0-9０-９]+)*)?$");
        return header.Success && rules.SpeakerSeparators.Contains(header.Groups["sep"].Value[0]);
    }
    internal static string Align(string source,string translated)
    {
        if(active.Value is null || !source.Contains('\n'))return translated;
        var lines=source.Replace("\r\n","\n").Split('\n');
        var values=translated.Replace("\r\n","\n").Split('\n');
        bool script=lines.Any(l=>l.TrimStart().StartsWith('/'));
        bool Key(string s)=>Protects(s)||WolfTranslationText.IsEventLine(s,script);
        var original=lines.Select((line,index)=>(line,index)).Where(p=>Key(p.line)).ToList();
        if(original.Count==0)return translated;
        var target=values.Select((line,index)=>(line,index)).Where(p=>Key(p.line)).ToList();
        if(original.Count==target.Count+1 && original[0].index==0 && Protects(original[0].line) &&
            Regex.IsMatch(original[0].line.Trim(),@"\p{L}[:：]$") &&
            original.Skip(1).Select(p=>p.line.Trim()).SequenceEqual(target.Select(p=>p.line.Trim())))
            target.Insert(0,(original[0].line,-1));
        if(target.Count!=original.Count)return translated;
        var built=new List<string>();int from=0,to=0;
        for(int i=0;i<=original.Count;i++)
        {
            var end=i==original.Count?lines.Length:original[i].index;
            var endValues=i==target.Count?values.Length:Math.Max(0,target[i].index);
            var section=values[from..endValues].ToList();
            if(section.Count>end-to)
            {
                for(int j=section.Count-1;j>=0&&section.Count>end-to;j--)if(string.IsNullOrWhiteSpace(section[j]))section.RemoveAt(j);
                if(section.Count>end-to)return translated;
            }
            built.AddRange(section);
            while(built.Count<end)built.Add("");
            if(i==original.Count)break;
            string wanted=original[i].line.Trim(), actual=target[i].line.Trim();
            if(wanted!=actual)
            {
                var separator=Regex.Match(wanted,@"[:：]\s*(?:[0-9０-９]+(?:[,，][0-9０-９]+)*)?$");
                if(!Protects(wanted)||!separator.Success||!actual.EndsWith(separator.Value,StringComparison.Ordinal)||!Protects(actual))return translated;
            }
            built.Add(original[i].line);
            from=target[i].index+1;to=end+1;
        }
        var changed=string.Join(source.Contains("\r\n")?"\r\n":"\n",built);
        return WolfTranslationText.Protect(source).Codes.SequenceEqual(WolfTranslationText.Protect(changed).Codes)?changed:translated;
    }
    private sealed class Scope(Rules? old):IDisposable {public void Dispose()=>active.Value=old;}
    internal static IDisposable ForGame(string exe)
    {
        var prior=active.Value;active.Value=null;
        try
        {
            string folder=Path.GetDirectoryName(exe)??"";
            string data=Path.Combine(folder,"Data");
            if(!Directory.Exists(folder))return new Scope(prior);
            var candidates=new[]{Path.Combine(data,"BasicData","CommonEvent.dat")}.Where(File.Exists)
                .Concat(Directory.EnumerateFiles(folder,"*.wolf")).Concat(Directory.Exists(data)?Directory.EnumerateFiles(data,"*.wolf"):[]).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if(candidates.Length>0)
            {
                string stamp=string.Join("|",candidates.Select(f=>f+":"+new FileInfo(f).Length+":"+File.GetLastWriteTimeUtc(f).Ticks));
                if(!cache.TryGetValue(exe,out var item)||item.Stamp!=stamp)cache[exe]=item=(stamp,Read(exe));
                active.Value=item.Rules;
            }
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException){ }
        return new Scope(prior);
    }
}
