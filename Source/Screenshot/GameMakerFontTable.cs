using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Compiled GameMaker exports can include an independent table. The first
// two rows associate fonts with language names. The final column numbers
// each record, including the two headers. Never modify the compiled game.
internal static class GameMakerFontTable
{
    private sealed record Cell(int Start,int Length,string Value,bool Quoted);
    private sealed record Sheet(string[] Languages,List<Cell[]> Rows);
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly Regex Typeface=new(@"^Languages/[\p{L}\p{N} _.-]{1,96}\.(?:ttf|otf)\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Paragraph=new(@"[^\r\n]+",RegexOptions.NonBacktracking);
    private static string PathOf(string exe) => Path.Combine(Path.GetDirectoryName(exe)!,"Languages","Languages.csv");

    private static IEnumerable<Cell[]> ParseRows(string text,CancellationToken token)
    {
        int cursor=text.StartsWith('\uFEFF')?1:0;
        if(text.Contains('\0'))throw new InvalidDataException();
        while(cursor<text.Length)
        {
            token.ThrowIfCancellationRequested();
            var row=new List<Cell>();
            while(true)
            {
                int start=cursor;
                bool quoted=cursor<text.Length&&text[cursor]=='"';
                if(quoted)
                {
                    cursor++;
                    while(true)
                    {
                        int i=text.IndexOf('"',cursor);
                        if(i<0)throw new InvalidDataException();
                        cursor=i+1;
                        if(cursor==text.Length||text[cursor]!='"')break;
                        cursor++;
                    }
                }
                // In these tables only a leading quote opens a quoted cell.
                // Literal quotes inside an unquoted label are ordinary text.
                else while(cursor<text.Length&&text[cursor] is not (',' or '\r' or '\n'))cursor++;
                if(cursor-start>65536||row.Count>=17)throw new InvalidDataException();
                string value=quoted?text[(start+1)..(cursor-1)].Replace("\"\"","\""):text[start..cursor];
                row.Add(new(start,cursor-start,value,quoted));
                if(cursor==text.Length)break;
                char next=text[cursor++];
                if(next==',')continue;
                if(next=='\r'&&cursor<text.Length&&text[cursor]=='\n')cursor++;
                if(next is not ('\r' or '\n'))throw new InvalidDataException();
                break;
            }
            yield return row.ToArray();
        }
    }
    private static string Label(string s)=>s.Trim().ToLowerInvariant() switch
    {
        "中文" or "简体中文" or "简中" or "chinese"=>"zh",
        "繁體中文" or "繁中"=>"zh-Hant",
        "日本語" or "japanese"=>"ja",
        "한국어" or "korean"=>"ko",
        "english"=>"en","русский"=>"ru","français"=>"fr","español"=>"es","deutsch"=>"de",
        _=>""
    };
    private static Sheet Parse(string text,string file,CancellationToken token,bool headerOnly=false)
    {
        var rows=new List<Cell[]>();
        string[] languages=[];
        int width=0;
        foreach(var row in ParseRows(text,token))
        {
            int index=rows.Count;
            if(index>=50000)throw new InvalidDataException();
            if(index==0)width=row.Length;
            if(width<3||row.Length!=width||
               (row[^1].Value!=index.ToString(CultureInfo.InvariantCulture)&&!(index>1&&row.All(c=>c.Value.Length==0))))
                throw new InvalidDataException();
            if(index==0)
            {
                foreach(var cell in row[..^1])
                    if(!Typeface.IsMatch(cell.Value)||!Regular(Path.Combine(Path.GetDirectoryName(file)!,Path.GetFileName(cell.Value))))
                        throw new InvalidDataException();
            }
            if(index==1)
            {
                languages=row[..^1].Select(c=>Label(c.Value)).ToArray();
                if(languages.Contains("")||languages.Distinct().Count()!=languages.Length)throw new InvalidDataException();
            }
            rows.Add(row);
            if(headerOnly&&index==2)break;
        }
        if(rows.Count<3)throw new InvalidDataException();
        return new(languages,rows);
    }
    internal static bool Detect(string exe)
    {
        string file=PathOf(exe);
        try
        {
            if(!Folder(Path.GetDirectoryName(file)!)||!Regular(file))return false;
            using var input=File.OpenRead(file);
            if(input.Length is <30 or >Limit)return false;
            using var reader=new StreamReader(input,Utf8,false);
            char[] header=new char[8192];
            int count=reader.ReadBlock(header);
            Parse(new string(header,0,count),file,default,true);
            return true;
        }
        catch(Exception ex)when(Recoverable(ex)){return false;}
    }
    private static bool Safe(string text) => ExternalLocaleCatalog.Eligible(text)&&RpgTextCatalog.IsText(text)&&
        !text.StartsWith('=')&&!TranslationLanguagePolicy.IsLanguageChoice(text);
    internal static void Read(GameInfo game,ScenarioCatalog scan)
    {
        string file=PathOf(game.ExePath);
        var path=ScenarioFilePatch.Originals(game).GetValueOrDefault(file,file);
        if(!Regular(path))throw new InvalidDataException();
        using var stream=File.OpenRead(path);
        scan.Reserve(stream.Length);
        byte[] bytes=Bytes(stream,stream.Length);
        var sheet=Parse(Utf8.GetString(bytes),file,scan.Token);
        for(int i=0;i<sheet.Languages.Length;i++)
        {
            var lines=new List<Line>();
            foreach(var record in sheet.Rows.Skip(2))
            {
                scan.Token.ThrowIfCancellationRequested();
                var cell=record[i];
                foreach(Match line in Paragraph.Matches(cell.Value))
                    if(Safe(line.Value.Trim()))lines.Add(new(cell.Start+line.Index,line.Value,"gamemaker-font-csv"));
            }
            scan.Add(file,"",bytes,"utf-8",lines,sheet.Languages[i]);
            GameNativeLocalization.Observe(game.ExePath,GameNativeLocalization.Locale(sheet.Languages[i]),file);
        }
    }
    internal static void Prepare(GameInfo game,string source,IReadOnlyDictionary<string,string> saved,ScenarioFilePatch plan,CancellationToken token)
    {
        string file=PathOf(game.ExePath);
        if(!Detect(game.ExePath))throw new InvalidDataException();
        byte[] raw;
        using(var stream=File.OpenRead(file))raw=Bytes(stream,stream.Length);
        string text=Utf8.GetString(raw);
        var sheet=Parse(text,file,token);
        int active=Array.IndexOf(sheet.Languages,source);
        if(active<0)throw new InvalidDataException();
        var output=new StringBuilder(text.Length);
        int at=0;
        foreach(var row in sheet.Rows.Skip(2))
        {
            token.ThrowIfCancellationRequested();
            var cell=row[active];
            string next=Paragraph.Replace(cell.Value,line=>
            {
                string key=line.Value.Trim();
                if(!Safe(key)||!saved.TryGetValue(key,out var value)||key==value||!Safe(value))return line.Value;
                int pad=line.Value.Length-line.Value.TrimStart().Length;
                return line.Value[..pad]+value+line.Value[(pad+key.Length)..];
            });
            if(next==cell.Value)continue;
            output.Append(text,at,cell.Start-at);
            if(cell.Quoted||next.IndexOfAny([',','"'])>=0)output.Append('"').Append(next.Replace("\"","\"\"")).Append('"');
            else output.Append(next);
            if(output.Length>Limit)throw new InvalidDataException();
            row[active]=cell with {Value=next};
            at=cell.Start+cell.Length;
        }
        if(at==0)return;
        string result=output.Append(text,at,text.Length-at).ToString();
        var check=Parse(result,file,token);
        if(check.Rows.Count!=sheet.Rows.Count||check.Rows.Where((row,n)=>
            !row.Select(c=>c.Value).SequenceEqual(sheet.Rows[n].Select(c=>c.Value))).Any())throw new InvalidDataException();
        plan.Add(file,raw,Utf8.GetBytes(result));
    }
}
