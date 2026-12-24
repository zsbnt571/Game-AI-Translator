using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class LocalGameReport
{
    internal sealed record Line(string Shown,string? Source,string? Translation,bool? CatalogHit);
    private static bool Sensitive(string text)=>text.Contains('@')||Regex.IsMatch(text,@"(?:sk[-_]|Bearer\s|api[\s_-]?key|[A-Za-z0-9_-]{36,})",RegexOptions.IgnoreCase)||
        (Environment.UserName.Length>1&&text.Contains(Environment.UserName,StringComparison.OrdinalIgnoreCase));
    private static string Key(string value)=>string.Concat(value.Where(c=>!char.IsWhiteSpace(c)));

    internal static async Task<string> WriteAsync(RecentGame record,GameInfo game,ApiSettings settings,Bitmap frame,
        RuntimeTranslationLine[] runtime,CancellationToken token)
    {
        var ocr=new OcrService();
        var languages=await ocr.GetAvailableLanguagesAsync();
        var chosen=new[]{settings.TargetLanguage,"en-US"}.Select(tag=>languages.FirstOrDefault(l=>
            l.Split('-')[0].Equals(tag.Split('-')[0],StringComparison.OrdinalIgnoreCase))).OfType<string>().Distinct().ToList();
        if(chosen.Count==0&&languages.Count>0)chosen.Add(languages[0]);
        if(chosen.Count==0)throw new IOException(UiLanguage.Text("此识别语言尚未安装，可直接查看截图核对。"));
        var regions=new List<(string Text,RectangleF Bounds)>();
        foreach(string lang in chosen)regions.AddRange(await ocr.ReadFrameRegionsAsync(frame,lang,token));
        return await Task.Run(()=>{
            var saved=TranslationOriginIndex.ReadSaved(game.ExePath,settings);
            var sources=saved?.Entries.Select(e=>e.Source).ToHashSet(StringComparer.Ordinal);
            if(sources==null&&CatalogTranslationPreparation.Supports(game))
                sources=CatalogTranslationPreparation.ReadCatalog(game,settings,token).Entries.Select(e=>e.Text).ToHashSet(StringComparer.Ordinal);
            var values=RpgTranslationCache.EffectiveForLocale(game.ExePath,settings,CatalogTranslationPreparation.Syntax(game.Engine));
            foreach(var row in runtime)if(row.Source.Length>0&&row.Translation.Length>0)values[row.Source]=row.Translation;
            var folder=Path.Combine(new GameMediaStore(record.Id,gameName:Sensitive(record.Name)?"Game":record.Name).ScreenshotDirectory,"Fusion reports");
            return Save(folder,record.Name,game.Engine,frame,regions,sources,values);
        },token);
    }

    internal static string Save(string parent,string game,string engine,Bitmap frame,IEnumerable<(string Text,RectangleF Bounds)> regions,
        IReadOnlySet<string>? catalog,IReadOnlyDictionary<string,string> values)
    {
        var originals=(catalog??new HashSet<string>()).Concat(values.Keys).Distinct(StringComparer.Ordinal).ToLookup(Key,StringComparer.Ordinal);
        var reverse=values.Where(pair=>!string.IsNullOrWhiteSpace(pair.Value)).ToLookup(pair=>Key(pair.Value),p=>p.Key,StringComparer.Ordinal);
        var blocks=regions.ToArray();
        var blackouts=blocks.Where(b=>Sensitive(b.Text)).Select(b=>RectangleF.Inflate(b.Bounds,6,4)).ToArray();
        using var image=new Bitmap(frame);
        using(var g=Graphics.FromImage(image))foreach(var box in blackouts)g.FillRectangle(Brushes.Black,box);
        var lines=new List<Line>();
        foreach(var block in blocks)
        {
            if(blackouts.Any(r=>r.IntersectsWith(block.Bounds)))continue;
            string shown=block.Text.Trim(),key=Key(shown);
            if(key.Length==0)continue;
            var matches=originals[key].Concat(reverse[key]).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            string? source=matches.Length==1?matches[0]:null;
            string? target=source is null?null:values.GetValueOrDefault(source);
            if(source!=null&&Sensitive(source)||target!=null&&Sensitive(target))continue;
            var row=new Line(shown,source,target,catalog==null||matches.Length>1?null:source!=null&&catalog.Contains(source));
            if(!lines.Contains(row))lines.Add(row);
        }
        Directory.CreateDirectory(parent);GameMediaStore.CheckPath(parent);
        string id=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")[..6];
        var staging=Path.Combine(parent,"."+id);Directory.CreateDirectory(staging);
        try
        {
            PortableDataStorage.WriteEncoded(Path.Combine(staging,"screen.png"), output => image.Save(output,ImageFormat.Png));
            TranslationStorage.WriteBytes(Path.Combine(staging,"report.json"),JsonSerializer.SerializeToUtf8Bytes(new {
                Version=BuildIdentity.ProductVersion,Game=Sensitive(game)?"Game":game,Engine=engine,Lines=lines
            },new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
            string path=Path.Combine(parent,id);Directory.Move(staging,path);return path;
        }
        finally{if(Directory.Exists(staging)){File.Delete(Path.Combine(staging,"screen.png"));File.Delete(Path.Combine(staging,"report.json"));Directory.Delete(staging);}}
    }
}
