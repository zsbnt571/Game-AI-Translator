using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Two independent, human-readable export formats. A locale is part of each
// source record so a value duplicated in another locale is never overwritten.
internal static class ExternalLocaleCatalog
{
    internal const string Cocos="Cocos2d-x";
    internal const string Love="LÖVE";
    internal const string Boundary="可预译外置语言表。应用译文后，在游戏中选择对应的原文语言。退出时恢复原文件。";
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly Regex Markup=new(@"[%#$@\\{}\[\]<>]|://|\p{Cc}|\p{Cf}|\u2028|\u2029",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private sealed record Segment(int Offset,int Length,string Language,string Source,string Kind);
    private sealed record Table(string File,string Family,byte[] Raw,string Text,List<Segment> Entries);
    private static string[] Locales(string root)
    {
        string folder=Path.Combine(root,"locale");
        string index=Path.Combine(folder,"langs.azr");
        if(!Regular(Path.Combine(root,"love.dll"))||!Folder(folder)||!Regular(index)||new FileInfo(index).Length>2048)return [];
        var lines=File.ReadAllLines(index,Utf8).Select(s=>s.Trim()).ToArray();
        if(lines.Length is <2 or >30||lines[^1]!="eof")return [];
        var locales=lines[..^1];
        if(locales.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=locales.Length)return [];
        foreach(string key in locales)
        {
            if(!Regex.IsMatch(key,"^[a-z]{2}(?:-[A-Za-z]{2,4})?$")||CatalogLanguageBranches.RowLocale(key).Length==0||
                !Folder(Path.Combine(folder,key))||!Regular(Path.Combine(folder,key,"ui.azr")))return [];
        }
        return locales;
    }

    internal static string? Detect(string root)
    {
        string resources=Path.Combine(root,"Resources"),events=Path.Combine(resources,"event");
        if(Regular(Path.Combine(root,"libcocos2d.dll"))&&Folder(resources)&&Folder(events)&&
            Regular(Path.Combine(events,"data_common.plist"))&&Regular(Path.Combine(events,"data_scenario.plist"))&&
            Magic(Path.Combine(events,"data_word.plist"),"<?xml"u8))
        {
            using var file=File.OpenRead(Path.Combine(events,"data_word.plist"));
            var prefix=Encoding.UTF8.GetString(Bytes(file,Math.Min(8192,file.Length)));
            if(prefix.Contains("<key>UI</key>")&&prefix.Contains("<key>_key</key>")&&prefix.Contains("<key>en</key>"))
                return Cocos;
        }
        if(Locales(root) is [var code,..])
        {
            using var file=File.OpenRead(Path.Combine(root,"locale",code,"ui.azr"));
            if(Regex.IsMatch(Encoding.UTF8.GetString(Bytes(file,Math.Min(4096,file.Length))),
                @"^\uFEFF?\d+\r?\n[^\r\n]+\r?\n\d+\r?\n[^\r\n]+\r?\n\d+\r?\n"))return Love;
        }
        return null;
    }
    internal static bool Matches(GameInfo game)
    {
        try{return Detect(Path.GetDirectoryName(game.ExePath)!)==game.Engine;}
        catch(Exception e)when(Recoverable(e)){return false;}
    }

    private static Dictionary<string,XElement> Pairs(XElement node)
    {
        var fields=new Dictionary<string,XElement>(StringComparer.Ordinal);
        if(node.Name!="dict")throw new InvalidDataException();
        var all=node.Elements().ToArray();
        if(all.Length%2!=0)throw new InvalidDataException();
        for(int i=0;i<all.Length;i+=2)
            if(all[i].Name!="key"||all[i].HasElements||!fields.TryAdd(all[i].Value,all[i+1]))throw new InvalidDataException();
        return fields;
    }
    internal static bool Eligible(string row)=>row.Length is >0 and <=2048&&row==row.Trim()&&!Markup.IsMatch(row)
        &&!GameResourcePath.IsProgram(row)&&!GameResourcePath.IsColorLiteral(row);
    private static List<Segment> Plist(string text,bool ui,CancellationToken token)
    {
        // Some exporters write a self-closing DOCTYPE. Remove only the exact
        // public Apple declaration, preserving line positions. No DTD loading.
        const string apple="<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\"";
        string clean=text.TrimStart('\uFEFF');
        foreach(string suffix in new[]{">","/>"})
        {
            var declaration=apple+suffix;
            int pos=clean.IndexOf(declaration,StringComparison.Ordinal);
            if(pos>=0&&pos<192)clean=clean.Remove(pos,declaration.Length).Insert(pos,new string(' ',declaration.Length));
        }
        var settings=new XmlReaderSettings{XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=Limit};
        using var reader=XmlReader.Create(new StringReader(clean),settings);
        var root=XDocument.Load(reader,LoadOptions.SetLineInfo).Root;
        if(root?.Name!="plist"||root.Elements().Count()!=1)throw new InvalidDataException();
        var top=Pairs(root.Elements().First());
        if(!top.TryGetValue(ui?"UI":"resources",out var group))throw new InvalidDataException();
        var offsets=new List<int>{text.Length-clean.Length};
        for(int n=0;n<clean.Length;n++)if(clean[n]=='\n'||clean[n]=='\r'&&(n+1==clean.Length||clean[n+1]!='\n'))offsets.Add(n+1+offsets[0]);
        var result=new List<Segment>();
        IEnumerable<XElement> parts=ui?[group]:Pairs(group).Values.Where(x=>x.Name=="array");
        foreach(var part in parts)
        {
            if(part.Name!="array")throw new InvalidDataException();
            foreach(var row in part.Elements("dict"))
            {
                token.ThrowIfCancellationRequested();
                var fields=Pairs(row);
                if(!fields.ContainsKey("_key")&&(ui||!fields.ContainsKey("id")))continue;
                var values=fields.Where(kv=>kv.Value.Name=="string"&&!kv.Value.HasElements&&
                    kv.Key is "jp" or "ja" or "zh" or "en" or "ko" or "ru" or "fr" or "es" or "de").ToArray();
                if(values.Length<2)continue;
                foreach(var (key,node) in values)
                {
                    var info=(IXmlLineInfo)node;
                    int start=offsets[info.LineNumber-1]+info.LinePosition-2;
                    if(start<0||!text.AsSpan(start).StartsWith("<string>"))continue;
                    start+=8;
                    int end=text.IndexOf("</string>",start,StringComparison.Ordinal);
                    if(end<start||end-start>24000||string.IsNullOrWhiteSpace(node.Value))continue;
                    string raw=text[start..end];
                    if(raw.Contains('<')||System.Net.WebUtility.HtmlDecode(raw)!=node.Value)continue;
                    result.Add(new(start,raw.Length,key=="jp"?"ja":key,node.Value,ui?"cocos-plist-ui":"cocos-plist-label"));
                }
            }
        }
        return result;
    }

    private static List<Segment> Azr(string text,string name,string locale,CancellationToken token,Action? incomplete=null)
    {
        var lines=new List<(int Offset,string Text)>();
        for(int n=text.StartsWith('\uFEFF')?1:0;n<text.Length;)
        {
            int end=text.IndexOfAny(['\r','\n'],n);
            if(end<0)end=text.Length;
            lines.Add((n,text[n..end]));
            if(lines.Count>100000)throw new InvalidDataException();
            n=end+1;
            if(n<text.Length&&text[end]=='\r'&&text[n]=='\n')n++;
        }
        var rows=new List<Segment>();
        bool ui=name=="ui.azr";
        bool dialogue=Regex.IsMatch(name,@"^dia[0-9]{1,4}\.azr$",RegexOptions.CultureInvariant);
        static bool Number(string v)=>v.Trim() is {Length:>0 and <=8} id&&id.All(char.IsAsciiDigit);
        void Add(int i,string kind)
        {
            string value=lines[i].Text;
            if(string.IsNullOrWhiteSpace(value)||value.Length>6000||value.Trim() is "nil" or "eof" or "true" or "false"||
                Number(value)||GameResourcePath.IsProgram(value)||GameResourcePath.IsColorLiteral(value))return;
            rows.Add(new(lines[i].Offset,value.Length,locale,value,kind));
        }
        if(ui)
        {
            var keys=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<lines.Count;i+=2)
            {
                token.ThrowIfCancellationRequested();
                if(i+1==lines.Count&&string.IsNullOrWhiteSpace(lines[i].Text))break;
                if(!Number(lines[i].Text)||!keys.Add(lines[i].Text.Trim())||i+1>=lines.Count)throw new InvalidDataException();
                Add(i+1,"love-ui");
            }
        }
        else if(dialogue)
        {
            // Keep the numeric boundaries. A blank separator before the
            // message is legal, but never guess at additional fields.
            bool partial=false;
            for(int i=0;i<lines.Count;)
            {
                token.ThrowIfCancellationRequested();
                if(!Number(lines[i].Text)){partial|=!string.IsNullOrWhiteSpace(lines[i++].Text);continue;}
                int next=i+1;
                while(next<lines.Count&&!Number(lines[next].Text))next++;
                int message=i+2;
                while(message<next&&string.IsNullOrWhiteSpace(lines[message].Text))message++;
                int end=message+1;
                while(end<next&&string.IsNullOrWhiteSpace(lines[end].Text))end++;
                if(message>=next||end!=next||lines[i+1].Text.Length>160)partial=true;
                else{Add(i+1,"love-speaker");Add(message,"love-dialogue");}
                i=next;
            }
            if(partial)incomplete?.Invoke();
        }
        else if(name is "lnames.azr" or "story.azr" or "trainings.azr" or "disc.azr")
            for(int i=0;i<lines.Count;i++){token.ThrowIfCancellationRequested();Add(i,"love-label");}
        return rows;
    }

    private static IEnumerable<(string File,string Locale)> Inputs(GameInfo game)
    {
        string root=Path.GetDirectoryName(game.ExePath)!;
        if(Detect(root)!=game.Engine)throw new InvalidDataException();
        if(game.Engine==Cocos)
        {
            foreach(var name in new[]{"data_word.plist","data_common.plist"})
                yield return(Path.Combine(root,"Resources","event",name),"");
        }
        if(game.Engine==Love)
            foreach(string lang in Locales(root))
            {
                string folder=Path.Combine(root,"locale",lang);
                foreach(string file in Find(folder,"*.azr").OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
                {
                    string name=Path.GetFileName(file);
                    if(name is "ui.azr" or "lnames.azr" or "story.azr" or "trainings.azr" or "disc.azr"||
                        Regex.IsMatch(name,@"^dia[0-9]{1,4}\.azr$"))yield return(file,CatalogLanguageBranches.RowLocale(lang));
                }
            }
    }

    private static Table Load(string path,string original,string locale,ScenarioCatalog scan)
    {
        if(!Regular(original))throw new InvalidDataException();
        using var stream=File.OpenRead(original);
        scan.Reserve(stream.Length);
        var raw=Bytes(stream,stream.Length);
        string text=Utf8.GetString(raw),name=Path.GetFileName(path);
        if(text.Contains('\0'))throw new InvalidDataException();
        try
        {
            var entries=locale.Length==0?Plist(text,name=="data_word.plist",scan.Token):Azr(text,name,locale,scan.Token,()=>scan.Issue(path));
            return new(path,name,raw,text,entries);
        }
        catch(XmlException e){throw new InvalidDataException(Protected,e);}
    }

    internal static void Read(GameInfo game,ScenarioCatalog scan)
    {
        var prior=ScenarioFilePatch.Originals(game);
        foreach(var (file,locale) in Inputs(game))
            scan.Try(file,()=>
            {
                var table=Load(file,prior.GetValueOrDefault(file,file),locale,scan);
                foreach(var branch in table.Entries.GroupBy(x=>x.Language))
                {
                    scan.Add(file,"",table.Raw,"utf-8",branch.Select(row=>new Line(row.Offset,row.Source,row.Kind)),branch.Key,table.Family);
                    GameNativeLocalization.Observe(game.ExePath,GameNativeLocalization.Locale(branch.Key),file);
                }
            });
    }

    internal static void Prepare(GameInfo game,string source,IReadOnlyDictionary<string,string> saved,ScenarioFilePatch patch,CancellationToken token)
    {
        if(source.Length==0)throw new InvalidDataException(Protected);
        var scan=new ScenarioCatalog(token,default,source);
        foreach(var (file,locale) in Inputs(game))
        {
            if(locale.Length>0&&!locale.Equals(source,StringComparison.OrdinalIgnoreCase))continue;
            var table=Load(file,file,locale,scan);
            var output=new StringBuilder();int end=0,changed=0;
            var written=new Dictionary<int,string>();
            foreach(var row in table.Entries.OrderBy(e=>e.Offset))
            {
                token.ThrowIfCancellationRequested();
                var text=row.Source.Trim();
                if(row.Language!=source||!Eligible(text)||TranslationLanguagePolicy.IsLanguageChoice(text)||
                    !saved.TryGetValue(text,out var translation)||!Eligible(translation)||translation==text||
                    translation is "nil" or "eof" or "true" or "false"||!translation.Any(char.IsLetter))continue;
                // Never edit control structures, attributes, ids or other
                // languages. Re-parse below before passing bytes to the ledger.
                string value=game.Engine==Cocos?System.Security.SecurityElement.Escape(translation)!:translation;
                var padding=row.Source.Length-row.Source.TrimStart().Length;
                if(row.Offset<end||output.Length+row.Offset-end+value.Length>Limit)throw new InvalidDataException();
                output.Append(table.Text,end,row.Offset-end).Append(row.Source,0,padding).Append(value)
                    .Append(row.Source,padding+text.Length,row.Source.Length-padding-text.Length);
                written.Add(row.Offset,row.Source[..padding]+translation+row.Source[(padding+text.Length)..]);
                end=row.Offset+row.Length;changed++;
            }
            if(changed==0)continue;
            var rewritten=output.Append(table.Text,end,table.Text.Length-end).ToString();
            var check=game.Engine==Cocos?Plist(rewritten,table.Family=="data_word.plist",token):Azr(rewritten,table.Family,locale,token);
            if(check.Count!=table.Entries.Count||check.Where((e,i)=>e.Kind!=table.Entries[i].Kind||e.Language!=table.Entries[i].Language||
                e.Source!=written.GetValueOrDefault(table.Entries[i].Offset,table.Entries[i].Source)).Any())throw new InvalidDataException();
            patch.Add(table.File,table.Raw,Utf8.GetBytes(rewritten));
        }
    }
}
