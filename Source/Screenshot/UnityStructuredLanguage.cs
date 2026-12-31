using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Typed resources inside StreamingAssets. A semicolon in dialogue is not an
// extra column. Sectioned files contain both keys and display values.
internal static class UnityStructuredLanguage
{
    private static readonly Regex Key = new(@"^[\p{L}0-9_][\p{L}\p{M}0-9_. -]{0,127}$", RegexOptions.CultureInvariant);
    // Brackets normally enclose variables. Confirm a standalone caption
    // only when two author tables independently localize the same unique key.
    // Load at most once in an active scope, only on a candidate label.
    private static readonly Regex Label=new(@"^\[\p{L}{2,48}\][.!。]?\z",RegexOptions.CultureInvariant);
    internal static bool LooksLikeCaption(string text)=>text.Length is >=4 and <=51&&Label.IsMatch(text);
    internal static HashSet<string> PairedCaptions(string exe)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        if(!Path.IsPathFullyQualified(exe))return result;
        try
        {
            string parent=Path.GetDirectoryName(exe)!;
            string data=Path.Combine(parent,Path.GetFileNameWithoutExtension(exe)+"_Data");
            string stream=Path.Combine(data,"StreamingAssets"),folder=Path.Combine(stream,"Localization");
            if(!ScenarioCatalog.Folder(data)||!ScenarioCatalog.Folder(stream)||!ScenarioCatalog.Folder(folder))return result;
            var en=Path.Combine(folder,"english");var zh=Path.Combine(folder,"chinese");
            if(!ScenarioCatalog.Folder(en)||!ScenarioCatalog.Folder(zh))return result;
            long budget=8*1024*1024;
            Dictionary<string,string>? Table(string file)
            {
                using var input=File.OpenRead(file);
                if(input.Length>4194304||(budget-=input.Length)<0)return null;
                var text=ScenarioCatalog.Decode(ScenarioCatalog.Bytes(input,input.Length),out _);
                using var reader=new StringReader(text);
                var rows=new Dictionary<string,string>(StringComparer.Ordinal);
                int lines=0;
                while(reader.ReadLine() is {} row)
                {
                    if(++lines>50000)return null;
                    int i=row.IndexOf(';');
                    if(i is <1 or >128||!Key.IsMatch(row[..i]))continue;
                    string id=row[..i];
                    if(!rows.TryAdd(id,row[(i+1)..].Trim()))rows[id]="";
                }
                return rows.Count>=3?rows:null;
            }
            var rejected=new HashSet<string>(StringComparer.Ordinal);
            foreach(string f in ScenarioCatalog.Find(en,"*.csv").Take(64))
            {
                string paired=Path.Combine(zh,Path.GetFileName(f));
                if(!ScenarioCatalog.Regular(paired)||Table(f) is not {} left||Table(paired) is not {} right)continue;
                foreach(var (key,source) in left)
                {
                    if(!LooksLikeCaption(source))continue;
                    if(!right.TryGetValue(key,out var translated)||!LooksLikeCaption(translated)||
                        !source.Any(char.IsAsciiLetter)||!translated.Any(c=>c is >= '\u3400' and <= '\u9fff'))
                        rejected.Add(source);
                    else result.Add(source);
                }
            }
            result.ExceptWith(rejected);
        }
        catch(Exception ex)when(ScenarioCatalog.Recoverable(ex)){result.Clear();}
        return result;
    }
    internal static bool Read(string name,string body,CancellationToken token,Action<string,string,string> emit)
    {
        var parts=name.Replace('\\','/').Split('/');
        if(parts.Length is <2 or >3)return false;
        var folder=parts[0].ToLowerInvariant();
        var file=parts[^1];
        if(folder is not ("localization" or "language" or "languages"))return false;
        if(body.Length>4194304)return false;
        string stem=Path.GetFileNameWithoutExtension(file);
        string code=(parts.Length==3 ? parts[1] : stem).ToLowerInvariant();
        // These aliases apply only to locale filenames inside this typed
        // format. Do not reinterpret general "id" fields as Indonesian.
        string? locale=code switch{
            "cz"=>"cs","dt"=>"de","ita"=>"it","kr"=>"ko","rus"=>"ru","sp"=>"es","vn"=>"vi",
            "ar" or "hu" or "id" or "pl" or "sk" or "th" or "tr" or "it" or "cs" or "vi"=>code,
            "cn" or "chinesesimplified"=>"zh","tw" or "chinesetraditional"=>"zh-Hant",
            _=>UnityTextResourceLanguageSelection.Locale(code)
        };
        if(locale==null || !Key.IsMatch(stem))return false;
        if(parts.Length==2 && file.EndsWith(".csv",StringComparison.OrdinalIgnoreCase))
        {
            if(!body.TrimStart('\uFEFF').StartsWith("key,value,version,sheet",StringComparison.OrdinalIgnoreCase))return false;
            bool header=true;int i=0;
            foreach(var row in UnityEmbeddedCatalog.Delimited(body.TrimStart('\uFEFF'),','))
            {
                token.ThrowIfCancellationRequested();
                if(header){header=false;continue;}
                i++;
                if(row.Length==4 && Key.IsMatch(row[0]) && row[1]!=row[0] && UnityLocaleFiles.Display(row[1]))
                    emit(locale,row[1],"row:"+i+"/column:1");
            }
            return true;
        }
        bool sectioned=parts.Length==2&&file.EndsWith(".txt",StringComparison.OrdinalIgnoreCase);
        if(!sectioned && !(parts.Length==3&&file.EndsWith(".csv",StringComparison.OrdinalIgnoreCase)))return false;
        if(body.IndexOf(';')<0||sectioned&&!body.TrimStart('\uFEFF',' ','\t','\n','\r').StartsWith('<'))return false;
        using var input=new StringReader(body.TrimStart('\uFEFF'));
        var rows=new List<(int Row,int Column,string Value)>();
        int lineNo=0,valid=0,invalid=0,sections=0;
        string section="";
        while(input.ReadLine() is {} line)
        {
            if(++lineNo>100000||rows.Count>=50000)return false;
            if((lineNo&127)==0)token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(line))continue;
            if(sectioned)
            {
                if(line.StartsWith('<')&&line.EndsWith('>')&&Key.IsMatch(line[1..^1]))
                {section=line[1..^1].ToLowerInvariant();sections++;continue;}
                if(section=="")return false;
                if(section is not ("ach" or "item" or "quests" or "ui" or "unit" or "eqs" or "p_skill" or "p_pskill") || !line.Contains(';'))
                {
                    string display=line.Trim();
                    if(!display.StartsWith("//")&&!display.StartsWith('@')&&!display.StartsWith('#')&&
                        UnityLocaleFiles.Display(display)&&display.Any(char.IsLetter))rows.Add((lineNo,0,display));
                    continue;
                }
            }
            int at=line.IndexOf(';');
            if(at<1||at>128||!Key.IsMatch(line[..at])){invalid++;continue;}
            valid++;
            var values=sectioned?line[(at+1)..].Split(';',4):new[]{line[(at+1)..]};
            // Known indexed forms: ID;label and ID;label;description.
            // Longer event / scripting formats are not guessed.
            if(values.Length>2)
            {
                if(UnityLocaleFiles.Display(line.Trim()))rows.Add((lineNo,0,line.Trim()));
                continue;
            }
            for(int col=0;col<values.Length;col++)
            {
                var value=values[col].Trim();
                if(value!=line[..at]&&UnityLocaleFiles.Display(value)&&value.Any(char.IsLetter))
                    rows.Add((lineNo,col+1,value));
            }
        }
        if(valid<3||invalid>valid/10||sectioned&&sections<2)return false;
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();
            emit(locale,row.Value,$"line:{row.Row}/column:{row.Column}");
        }
        return true;
    }
}
