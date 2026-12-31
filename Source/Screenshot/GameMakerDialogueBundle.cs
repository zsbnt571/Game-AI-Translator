using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Some GameMaker games concatenate "/language/", a locale subdirectory
// and fixed filenames. Only open immediate children of that directory.
// A VM string is evidence of a reference, never itself a sentence.
internal static class GameMakerDialogueBundle
{
    internal const string Kind="gamemaker-language-entry";
    private static readonly Regex Dialogue=new(@"\Adialogue(?:_[a-zA-Z0-9_-]{1,66})?\.json\z",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    private static readonly Regex Suffix=new(@" +\([A-Z]{2}\)$",RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding Utf8=new(false,true);
    internal static bool Reference(string name)=>name is "/language/" or "/lang.txt"||
        name.StartsWith('/')&&Dialogue.IsMatch(name[1..]);
    internal static bool Possible(string root)=>Folder(Path.Combine(root,"language"));

    internal static bool Allowed(string root,string file)
    {
        var parent=Path.GetDirectoryName(file);
        if(parent==null||!string.Equals(Path.GetDirectoryName(parent),Path.Combine(root,"language"),StringComparison.OrdinalIgnoreCase))return false;
        string name=Path.GetFileName(file);
        return (name.Equals("lang.txt",StringComparison.OrdinalIgnoreCase)||Dialogue.IsMatch(name))&&
            Possible(root)&&Folder(parent)&&Regular(file);
    }

    private static bool Eligible(ISet<string> refs)=>refs.Contains("/language/")&&refs.Contains("/lang.txt")&&
        refs.Any(n=>n.Length>1&&n[0]=='/'&&Dialogue.IsMatch(n[1..]));
    private static string Locale(string label)
    {
        string language=Suffix.Replace(label.Trim(),"");
        return language.ToLowerInvariant() switch
        {
            "english"=>"en","japanese"=>"ja","korean"=>"ko","french"=>"fr","german"=>"de",
            "chinese (simplified)"=>"zh","chinese (traditional)"=>"zh-Hant",
            _=>CatalogLanguageBranches.RowLocale(language)
        };
    }
    private static bool Text(string value)=>RpgTextCatalog.IsText(value)&&!value.Any(char.IsControl)&&
        !value.Contains("://")&&!value.Contains('@')&&!GameResourcePath.IsFile(value)&&
        !GameResourcePath.IsProgram(value)&&!value.TrimStart().StartsWith("//",StringComparison.Ordinal);

    internal static void Read(string root,ISet<string> refs,ScriptOfflineCatalog output,CancellationToken token)
    {
        if(!Possible(root)||!Eligible(refs))return;
        int budget=32*1024*1024,files=0;
        var directories=Directory.EnumerateDirectories(Path.Combine(root,"language")).Take(33).ToArray();
        if(directories.Length>32){output.Issue(root,GameMakerGameAdapter.CatalogBoundary);return;}
        byte[] Load(string file)
        {
            token.ThrowIfCancellationRequested();
            if(++files>384||!Allowed(root,file))throw new InvalidDataException();
            using var input=File.OpenRead(file);
            if(input.Length is <=0 or >4194304||input.Length>budget)throw new InvalidDataException();
            budget-=(int)input.Length;
            var bytes=new byte[input.Length];input.ReadExactly(bytes);return bytes;
        }
        foreach(string dir in directories)
        {
            token.ThrowIfCancellationRequested();
            if(!Folder(dir))continue;
            string label=Path.GetFileName(dir),locale=Locale(label),file=Path.Combine(dir,"lang.txt");
            if(locale.Length==0||!Allowed(root,file))continue;
            try
            {
                var bytes=Load(file);
                var table=Utf8.GetString(bytes).TrimStart('\uFEFF');
                if(table.Contains('\0'))throw new InvalidDataException();
                var lines=table.ReplaceLineEndings("\n").Split('\n');
                if(lines.Length is <8 or >40000||!string.Equals(label,lines[0].Trim(),StringComparison.OrdinalIgnoreCase))continue;
                var scripts=Find(dir,"*.json").Where(path=>Allowed(root,path)&&refs.Contains("/"+Path.GetFileName(path)))
                    .Take(129).ToArray();
                if(scripts.Length is 0 or >128){if(scripts.Length>128)output.Issue(dir,GameMakerGameAdapter.CatalogBoundary);continue;}
                bool verified=false;
                foreach(string scene in scripts)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var image=Load(scene);
                        using var doc=JsonDocument.Parse(Utf8.GetString(image).TrimStart('\uFEFF'),
                            new JsonDocumentOptions{AllowTrailingCommas=true,MaxDepth=8});
                        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
                        var groups=new HashSet<string>(StringComparer.Ordinal);
                        var rows=new List<(string Path,string Value)>();
                        int confirmed=0;
                        foreach(var field in doc.RootElement.EnumerateObject())
                        {
                            if(!groups.Add(field.Name)||groups.Count>2048)throw new InvalidDataException();
                            if(!refs.Contains(field.Name)||field.Name.Length>128||field.Name.Contains('/'))continue;
                            if(field.Value.ValueKind!=JsonValueKind.Array)continue;
                            int index=0,start=rows.Count;
                            foreach(var line in field.Value.EnumerateArray())
                            {
                                if((index&127)==0)token.ThrowIfCancellationRequested();
                                if(index>=10000||line.ValueKind!=JsonValueKind.String||rows.Count>=40000)throw new InvalidDataException();
                                string value=line.GetString()!;
                                if(Text(value))rows.Add(("/"+field.Name+"/"+index,value));
                                index++;
                            }
                            if(rows.Count>start)confirmed++;
                        }
                        if(confirmed<2)continue;
                        verified=true;
                        string hash=Convert.ToHexString(SHA256.HashData(image));
                        output.ReadFile(scene);
                        foreach(var row in rows)output.Add(row.Value,scene,row.Path,hash,Kind,locale);
                    }
                    catch(Exception error)when(Recoverable(error)||error is JsonException)
                    {output.Issue(scene,GameMakerGameAdapter.CatalogBoundary);}
                }
                if(!verified)continue;
                output.ReadFile(file);
                string digest=Convert.ToHexString(SHA256.HashData(bytes));
                for(int i=1;i<lines.Length;i++)
                {
                    if((i&127)==0)token.ThrowIfCancellationRequested();
                    if(Text(lines[i]))output.Add(lines[i],file,"line:"+(i+1),digest,Kind,locale);
                }
            }
            catch(Exception error)when(Recoverable(error)){output.Issue(file,GameMakerGameAdapter.CatalogBoundary);}
        }
    }
}
