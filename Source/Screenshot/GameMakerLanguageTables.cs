using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace ScreenshotTranslationUiTester;

// Literal table references and a typed locale header are both required.
// Never collect the GameMaker string heap as candidate dialogue.
internal static class GameMakerLanguageTables
{
    internal const string Kind="gamemaker-locale-csv";
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly Regex Key=new(@"^[\p{L}\d_][\p{L}\d_./:\-]{0,159}$",RegexOptions.CultureInvariant);
    private static string Locale(string value)=>value.Trim().ToLowerInvariant() switch
    {
        "kr"=>"ko","cn"=>"zh","tw"=>"zh-Hant",
        _=>CatalogLanguageBranches.RowLocale(value)
    };

    internal static bool Parse(byte[] bytes,string file,Func<string,bool> references,ScriptOfflineCatalog catalog,CancellationToken token)
    {
        if(bytes.Length is 0 or >4194304)return false;
        var text=Utf8.GetString(bytes).TrimStart('\uFEFF');
        if(text.Contains('\0'))return false;
        using var csv=new TextFieldParser(new StringReader(text)){HasFieldsEnclosedInQuotes=true,TrimWhiteSpace=false};
        csv.SetDelimiters(Path.GetExtension(file).Equals(".tsv",StringComparison.OrdinalIgnoreCase)?"\t":",");
        var header=csv.ReadFields();
        if(header is not {Length:>=3 and <=32}||header[0].Trim().ToLowerInvariant() is not
            ("key_lang" or "key" or "id" or "text_id" or "string_id" or "identifier" or "key_language"))return false;
        var languages=header.Select((v,i)=>i==0?"":Locale(v)).ToArray();
        var declared=languages.Where(l=>l.Length>0).ToArray();
        if(declared.Length<2||declared.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=declared.Length)return false;
        var rows=new List<(string[] values,int number)>();
        var unique=new HashSet<string>(StringComparer.Ordinal);
        int confirmed=0,line=1;
        while(!csv.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            if(++line>40001)return false;
            var row=csv.ReadFields();
            if(row==null||row.Length==0||row.All(string.IsNullOrWhiteSpace))continue;
            string key=row[0].Trim();
            if(key.StartsWith("/*",StringComparison.Ordinal)||key.StartsWith('#')||key.StartsWith("//",StringComparison.Ordinal))continue;
            if(row.Length!=header.Length||!Key.IsMatch(key)||!unique.Add(key))return false;
            if(confirmed<2&&references(key))confirmed++;
            rows.Add((row,line));
        }
        if(confirmed<2)return false;
        string hash=Convert.ToHexString(SHA256.HashData(bytes));
        foreach(var (values,number) in rows)
        {
            token.ThrowIfCancellationRequested();
            for(int i=1;i<values.Length;i++)
            {
                var value=values[i];
                if(languages[i].Length==0||value==values[0]||!RpgTextCatalog.IsText(value)||value.TrimStart().StartsWith('='))continue;
                catalog.Add(value,file,$"row:{number}/column:{i+1}",hash,Kind,languages[i]);
            }
        }
        catalog.ReadFile(file);
        return true;
    }

    // This stream has already passed the normal FORM/resource capability check.
    // Only load the bounded STRG chunk when a root-level locale table exists.
    internal static HashSet<string> References(Stream input,CancellationToken token)
    {
        var refs=new HashSet<string>(StringComparer.Ordinal);
        using var reader=new BinaryReader(input,Utf8,true);
        input.Position=8;
        for(int chunk=0;chunk<128&&input.Position+8<=input.Length;chunk++)
        {
            token.ThrowIfCancellationRequested();
            uint tag=reader.ReadUInt32(),size=reader.ReadUInt32();
            long start=input.Position;
            if(size>input.Length-start)return refs;
            if(tag!=0x47525453){input.Position+=size;continue;}
            if(size is <4 or >33554432)return refs;
            byte[] data=reader.ReadBytes((int)size);if(data.Length!=size)return refs;
            int count=BinaryPrimitives.ReadInt32LittleEndian(data);
            if(count<1||count>400000||count*4+4>size)return refs;
            for(int i=0;i<count;i++)
            {
                if(i%1024==0)token.ThrowIfCancellationRequested();
                long at=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4+i*4))-start;
                if(at<count*4+4||at+5>size)continue;
                int len=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)at));
                if(len is <=0 or >480||at+len+5>size||data[at+4+len]!=0)continue;
                string v=Utf8.GetString(data,(int)at+4,len);
                if(Key.IsMatch(v)||GameMakerDialogueBundle.Reference(v))refs.Add(v);
            }
            return refs;
        }
        return refs;
    }

    private static bool TableDirectory(string? name)=>name?.ToLowerInvariant() is
        "languages" or "lang" or "locale" or "locales" or "localization" or "translations" or "i18n";
    internal static bool TablePath(string root,string file)
    {
        string? folder=Path.GetDirectoryName(file);
        if(folder==null)return false;
        if(string.Equals(folder,root,StringComparison.OrdinalIgnoreCase))return true;
        return TableDirectory(Path.GetFileName(folder)) &&
            string.Equals(Path.GetDirectoryName(folder),root,StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(folder)&&(File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0;
    }
    private static IEnumerable<FileInfo> Tables(DirectoryInfo root)
    {
        foreach(var f in root.EnumerateFiles().Take(2048))yield return f;
        foreach(var dir in root.EnumerateDirectories().Take(256))
            if(TableDirectory(dir.Name)&&(dir.Attributes&FileAttributes.ReparsePoint)==0)
                foreach(var f in dir.EnumerateFiles().Take(256))yield return f;
    }

    internal static RpgTextCatalogResult WithTables(RpgTextCatalogResult display,string resource,string hash,Stream input,ApiSettings settings,CancellationToken token)
    {
        var dir=new DirectoryInfo(Path.GetDirectoryName(resource)!);
        var catalog=new ScriptOfflineCatalog();
        HashSet<string>? refs=null;
        int total=0,matched=0;
        try
        {
            foreach(var f in Tables(dir))
            {
                token.ThrowIfCancellationRequested();
                if(f.Extension.ToLowerInvariant() is not (".csv" or ".tsv")||(f.Attributes&FileAttributes.ReparsePoint)!=0||
                    f.Length is 0 or >4194304)continue;
                refs??=References(input,token);
                var relative=Path.GetRelativePath(dir.FullName,f.FullName).Replace('\\','/');
                if(!refs.Contains(relative))continue;
                if(++matched>12||(total+=checked((int)f.Length))>16777216){catalog.Issue(f.FullName,CatalogReadReportLimit);break;}
                try
                {
                    using var stream=f.OpenRead();
                    if(stream.Length!=f.Length||stream.Length>4194304)continue;
                    var bytes=new byte[stream.Length];stream.ReadExactly(bytes);
                    Parse(bytes,f.FullName,refs.Contains,catalog,token);
                }
                catch(Exception e)when(e is DecoderFallbackException or IOException or UnauthorizedAccessException or MalformedLineException)
                {catalog.Issue(f.FullName,OfflineTranslationCapabilities.NoReader);}
            }
        }
        catch(Exception e)when(e is IOException or DecoderFallbackException or UnauthorizedAccessException)
        { catalog.Issue(resource,OfflineTranslationCapabilities.NoReader); }
        try
        {
            if(GameMakerDialogueBundle.Possible(dir.FullName))
            {
                refs??=References(input,token);
                GameMakerDialogueBundle.Read(dir.FullName,refs,catalog,token);
            }
            if(GameMakerLocaleJson.Possible(dir.FullName))
            {
                refs??=References(input,token);
                GameMakerLocaleJson.Read(dir.FullName,refs,catalog,token);
            }
        }
        catch(Exception ex)when(ScenarioCatalog.Recoverable(ex)){catalog.Issue(resource,OfflineTranslationCapabilities.NoReader);}
        if(refs==null&&matched==0)return display;
        var table=catalog.Finish(settings,originalFallback:false);
        var add=(table.Origins??[]).Select(o=>o with{SchemaFile=resource,SchemaHash=hash});
        return display with{
            Texts=display.Texts.Concat(table.Texts).Distinct(StringComparer.Ordinal).ToArray(),
            Files=display.Files+table.Files,Unreadable=[..display.Unreadable,..table.Unreadable],
            AvailableLanguages=table.AvailableLanguages,SelectedLanguage=table.SelectedLanguage,SkippedByLanguage=table.SkippedByLanguage,
            TrustedSourceTexts=table.TrustedSourceTexts,Origins=[..display.Origins??[],..add],
            Report=new(false,[..display.Report?.Issues??[],..table.Report?.Issues??[]])
        };
    }
    private const string CatalogReadReportLimit="目录读取达到数量或时间上限，已保留读出的文字。";

    internal static void Validate(string exe,IEnumerable<CatalogTextOrigin> origins,CancellationToken token)
    {
        var root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        foreach(var origin in origins.Where(o=>o.Kind is Kind or GameMakerLocaleJson.Kind or GameMakerDialogueBundle.Kind).DistinctBy(o=>o.File,StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            string target=Path.GetFullPath(origin.File);
            bool json=origin.Kind==GameMakerLocaleJson.Kind;
            if(origin.Kind==GameMakerDialogueBundle.Kind?!GameMakerDialogueBundle.Allowed(root,target):
                json?!GameMakerLocaleJson.Allowed(root,target):!TablePath(root,target)||
                Path.GetExtension(target).ToLowerInvariant() is not (".csv" or ".tsv")||
                (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)throw new IOException(Changed);
            using var stream=File.OpenRead(target);
            if(stream.Length>(json?10485760:4194304)||Convert.ToHexString(SHA256.HashData(stream))!=origin.ContentHash)throw new IOException(Changed);
        }
    }
    private const string Changed="GameMaker 主资源已更新，请重新读取原文。";
}
