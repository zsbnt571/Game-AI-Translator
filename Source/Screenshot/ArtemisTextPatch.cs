using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class ArtemisScenario
{
    internal const string Boundary="可预译明文对白和选项。添加补丁后启动，退出自动移除临时脚本，不改原包。";
    static readonly Encoding Strict=new UTF8Encoding(false,true);
    static string Single(string root)
    {
        string[] list=Packages(root).Take(2).ToArray();
        if(list.Length!=1||!Magic(list[0],"pf6"u8)||!Path.GetExtension(list[0]).Equals(".pfs",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        return list[0];
    }
    internal static bool CanPatch(GameInfo game)
    {
        try
        {
            string root=Path.GetDirectoryName(game.ExePath)!;
            using var stream=File.OpenRead(Single(root));
            foreach(var f in Index(stream))
            {
                if(!IsScenario(f.Name))continue;
                stream.Position=f.Offset;
                return f.Size>=9&&Bytes(stream,5).AsSpan().SequenceEqual("ASB\0\0"u8);
            }
        }
        catch(Exception e)when(Recoverable(e)){}
        return false;
    }
    internal static string LooseName(string name)
    {
        if(name.Length>240||!IsScenario(name))throw new InvalidDataException();
        string[] parts=name.Split('/');
        if(parts.Length>12)throw new InvalidDataException();
        foreach(string piece in parts)
        {
            if(piece.Length==0||piece.Length>128||piece[0] is '.' or ' '||piece[^1] is '.' or ' '||
               !piece.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-' or '.' or ' ')||
               Regex.IsMatch(piece.Split('.')[0].TrimEnd(),@"^(?:CON|PRN|AUX|NUL|(?:COM|LPT)[0-9])$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase))
                throw new InvalidDataException();
        }
        return Path.Combine(parts);
    }
    internal static byte[] TranslateAsb(byte[] data,IReadOnlyDictionary<string,string> translations,ISet<string>? fontLines=null)
    {
        var rows=Asb(data);
        using var output=new MemoryStream();
        int begin=0;
        foreach(var row in rows)
        {
            string source=row.Text.Trim();
            if(!translations.TryGetValue(source,out var t)||string.IsNullOrWhiteSpace(t)||source==t||t.Length>6000||
               t.Any(char.IsControl)||t.TrimStart().StartsWith('&')||t.Contains("://",StringComparison.Ordinal))continue;
            if(row.Kind=="artemis-print"&&t.Any(c=>c is >= '\u4e00' and <= '\u9fff'))fontLines?.Add(t);
            int lenPos=row.Position-4;
            int size=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(lenPos));
            byte[] value=Strict.GetBytes(t);
            if(output.Length+lenPos-begin+value.Length+4>Limit)throw new InvalidDataException();
            output.Write(data,begin,lenPos-begin);
            output.Write(BitConverter.GetBytes(value.Length));
            output.Write(value);
            begin=row.Position+size; // keep the original NUL terminator
        }
        if(begin==0)return data;
        if(output.Length+data.Length-begin>Limit)throw new InvalidDataException();
        output.Write(data,begin,data.Length-begin);
        var translated=output.ToArray();
        if(Asb(translated).Length!=rows.Length)throw new InvalidDataException();
        return translated;
    }
    internal static void Prepare(GameInfo game,IReadOnlyDictionary<string,string> map,ScenarioFilePatch plan,CancellationToken token)
    {
        string root=Path.GetDirectoryName(game.ExePath)!;
        using var stream=File.OpenRead(Single(root));
        var list=Index(stream).Where(f=>IsScenario(f.Name)).ToArray();
        if(list.Length>4096||list.Sum(f=>(long)f.Size)>128L*1024*1024)throw new InvalidDataException();
        var destinations=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fontLines=new HashSet<string>(StringComparer.Ordinal);
        foreach(var f in list)
        {
            token.ThrowIfCancellationRequested();
            var full=GameMakerGameAdapter.InGame(game.ExePath,LooseName(f.Name));
            if(!destinations.Add(full)||File.Exists(full)||Directory.Exists(full))throw new InvalidDataException();
            stream.Position=f.Offset;
            byte[] original=Bytes(stream,f.Size);
            byte[] changed=TranslateAsb(original,map,fontLines);
            if(ReferenceEquals(original,changed))continue;
            plan.Add(full,null,changed);
        }
        // The offline patch has its own ledger. A verified system macro and
        // font belong in that same restore unit, never install a live adapter.
        if(fontLines.Count>0&&CanLive(game))
        {
            token.ThrowIfCancellationRequested();
            var macro=FontOverlay(Overlay(game,null),fontLines);
            string font=Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");
            GameFontCoverage.RequireChinesePayload(font);
            plan.Add(GameMakerGameAdapter.InGame(game.ExePath,Macro),null,macro);
            plan.Add(GameMakerGameAdapter.InGame(game.ExePath,Font),null,File.ReadAllBytes(font));
        }
    }
}
