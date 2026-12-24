using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class RgssMessageEscapes
{
    private static readonly AsyncLocal<string[]?> active=new();
    private static readonly ConcurrentDictionary<string,(string Stamp,string[] Commands)> cache=new(StringComparer.OrdinalIgnoreCase);
    // Only literal, unbounded substitutions are prefixes. Parameterized Ruby patterns
    // and custom extended commands still consume their complete argument or identifier.
    private static readonly Regex Literal=new(@"(?m)^[ \t]*(?:\w+\.)?gsub!?\(\s*/\\\\([a-zA-Z]{1,24})/i?\s*,",RegexOptions.Compiled);
    private sealed class Scope(string[]? previous):IDisposable { public void Dispose()=>active.Value=previous; }
    internal static IDisposable ForGame(string exe)
    {
        var prior=active.Value;
        active.Value=null;
        try
        {
            var folder=Path.GetDirectoryName(exe);
            if(folder is null||!File.Exists(Path.Combine(folder,"Game.ini")))return new Scope(prior);
            string stamp=string.Join("|",new[]{new FileInfo(Path.Combine(folder,"Game.ini"))}
                .Concat(new DirectoryInfo(folder).EnumerateFiles("*.rgss*"))
                .Concat(Directory.Exists(Path.Combine(folder,"Data"))?new DirectoryInfo(Path.Combine(folder,"Data")).EnumerateFiles("Scripts.*"):[])
                .Select(f=>f.FullName+":"+f.Length+":"+f.LastWriteTimeUtc.Ticks));
            if(!cache.TryGetValue(exe,out var hit)||hit.Stamp!=stamp)
            {
                var engine=RgssGameAdapter.Detect(exe);var commands=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(engine!=null)foreach(var script in RgssScriptBundle.Read(RgssGameAdapter.ScriptBytes(exe,engine)))
                    foreach(Match m in Literal.Matches(Encoding.ASCII.GetString(RgssScriptBundle.Inflate(script.Packed))))commands.Add(m.Groups[1].Value);
                cache[exe]=hit=(stamp,commands.OrderByDescending(c=>c.Length).ToArray());
            }
            active.Value=hit.Commands;
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException){ }
        return new Scope(prior);
    }
    internal static int Length(Match match,string text)
    {
        string s=match.Value;
        if(active.Value is not {Length:>0} commands || s.Length<3 || s[0]!='\\' || !s[1..].All(char.IsAsciiLetter)
            || match.Index+s.Length<text.Length && text[match.Index+s.Length]=='<')return s.Length;
        foreach(string code in commands)if(s.AsSpan(1).StartsWith(code,StringComparison.OrdinalIgnoreCase))return code.Length+1;
        return s.Length;
    }
}
