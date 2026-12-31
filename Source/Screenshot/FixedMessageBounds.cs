using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed record FixedMessageBounds(double Pixels, double FontPixels, System.Windows.Media.FontFamily Family)
{
    private static readonly AsyncLocal<IReadOnlyDictionary<string,FixedMessageBounds>?> current = new();
    internal static FixedMessageBounds? Get(string source) => current.Value?.GetValueOrDefault(source);
    internal int Measure(string text)
    {
        if(text.Length==0)return 0;
        var shaped=new FormattedText(text,CultureInfo.GetCultureInfo("zh-CN"),System.Windows.FlowDirection.LeftToRight,
            new Typeface(Family,System.Windows.FontStyles.Normal,System.Windows.FontWeights.Normal,System.Windows.FontStretches.Normal),
            FontPixels,System.Windows.Media.Brushes.Black,1);
        return (int)Math.Ceiling(shaped.WidthIncludingTrailingWhitespace*16);
    }
    private static readonly Regex Icon=new(@"\\iS?\[(\d{1,4})\]",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal IReadOnlyDictionary<int,int>? Icons { get; init; }
    internal int MeasureLine(string line,IReadOnlyList<string> codes)
    {
        int inline=0;
        string glyphs=Regex.Replace(line,@"⟦RPG(\d+)⟧",token=>{
            if(!int.TryParse(token.Groups[1].Value,out int n)||n>=codes.Count)return "";
            string code=codes[n];
            var icon=Icon.Match(code);
            if(icon.Success && icon.Length==code.Length && Icons!=null)
                inline+=16*Icons.GetValueOrDefault(int.Parse(icon.Groups[1].Value));
            return "";
        });
        return Measure(glyphs)+inline;
    }
    internal bool DisplayWraps { get; init; }
    internal int Widest(string text,EmbeddedTextSyntax syntax)
    {
        var run=GameTranslationLiterals.Syntax(text.Replace("\r\n","\n"),syntax);
        return run.Text.Split('\n').Max(line=>MeasureLine(line,run.Codes));
    }
    internal bool CanMeasure(string text, EmbeddedTextSyntax syntax)
    {
        var run=GameTranslationLiterals.Syntax(text,syntax);
        // A renderer-specific fallback font or a variable-width substitution is not a demonstrated fixed width.
        if(run.Codes.Any(code=>!Icon.IsMatch(code) || Icons==null ||
            !Icons.ContainsKey(int.Parse(Icon.Match(code).Groups[1].Value))))return false;
        var face=new Typeface(Family,System.Windows.FontStyles.Normal,System.Windows.FontWeights.Normal,System.Windows.FontStretches.Normal);
        if(!face.TryGetGlyphTypeface(out var glyphs))return false;
        return Regex.Replace(run.Text,@"⟦RPG\d+⟧","").EnumerateRunes().All(r=>Rune.IsWhiteSpace(r) || glyphs.CharacterToGlyphMap.TryGetValue(r.Value,out var glyph) && glyph!=0);
    }
    internal static string? Limit(string source,string translation,EmbeddedTextSyntax syntax)
    {
        var box=Get(source);
        if(box==null||box.DisplayWraps||!box.CanMeasure(source,syntax)||!box.CanMeasure(translation,syntax))return null;
        int sourceWidth=box.Widest(source,syntax),translatedWidth=box.Widest(translation,syntax);
        // The source is the in-game control sample. A failing control cannot justify rewriting the translation.
        if(sourceWidth>box.Pixels*16 || translatedWidth<=sourceWidth || translatedWidth<=box.Pixels*16)return null;
        return box.Description(source);
    }
    internal string Description(string source)=>$"{source.Count(c=>c=='\n')+1} authored lines, {Pixels:0} pixels per line at {FontPixels:0.##} px; aim for at most {Math.Max(1,(int)(Pixels/FontPixels))} full-width characters per line";
    private sealed class Scope(IReadOnlyDictionary<string,FixedMessageBounds>? old):IDisposable{public void Dispose()=>current.Value=old;}
    internal static IDisposable Use(IReadOnlyDictionary<string,FixedMessageBounds> map){var old=current.Value;current.Value=map;return new Scope(old);}
    internal static IDisposable ForRuntime(string exe,EmbeddedTextSyntax syntax)
    {
        var empty=new Dictionary<string,FixedMessageBounds>();
        if(syntax is not (EmbeddedTextSyntax.Rpg or EmbeddedTextSyntax.Wolf))return Use(empty);
        string folder=Path.Combine(TranslationRoute.DataRoot(exe),"catalog-scan-182");
        if(!Directory.Exists(folder))return Use(empty);
        // Layout estimates are optional, including while another process
        // refreshes a cached catalogue. Never block a live session on them.
        try{
            foreach(var file in Directory.EnumerateFiles(folder,"catalog-*.json").OrderByDescending(File.GetLastWriteTimeUtc)){
                var cache=CatalogPersistence182.Read<CatalogRead182.Cache>(file);
                if(cache?.Snapshot?.Catalog is {Entries:not null} catalog)return Use(Discover(exe,catalog));
            }
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){}
        return Use(empty);
    }
    internal static Dictionary<string,FixedMessageBounds> Discover(string exe, ExperimentalRpgCatalog.Result catalog)
    {
        var result=new Dictionary<string,FixedMessageBounds>(StringComparer.Ordinal);
        string dir=Path.GetDirectoryName(exe)!;
        try{
            if(catalog.Engine=="WOLF RPG Editor"){
                var box=WolfBounds(dir);
                if(box!=null)foreach(var group in catalog.Entries.GroupBy(e=>e.Text)){
                    // Script-input bundles and string assignments may use a completely different renderer.
                    if(group.All(e=>e.Kind=="wolf-display-command" && Regex.IsMatch(e.Location,@"/command:\d+:101/text:0$")) &&
                       !group.Key.Split('\n').Any(l=>l.TrimStart().StartsWith('/')) && !Icon.Replace(group.Key,"").Contains('\\'))result[group.Key]=box;
                }
            }else if(catalog.Engine is "RPG Maker MV" or "RPG Maker MZ")ReadRpg(dir,catalog,result);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException or FormatException){result.Clear();}
        return result;
    }
    private static FixedMessageBounds? WolfBounds(string dir)
    {
        string basic=Path.Combine(dir,"Data","BasicData"),game=Path.Combine(basic,"Game.dat"),common=Path.Combine(basic,"CommonEvent.dat");
        if(!File.Exists(game)||!File.Exists(common))return null;
        byte[] bytes=File.ReadAllBytes(game);
        WolfTextCatalog.ReadGame(bytes,()=>{});
        using var reader=new BinaryReader(new MemoryStream(bytes));reader.BaseStream.Position=10;
        byte[] Block(){int n=reader.ReadInt32();if(n<0||n>reader.BaseStream.Length-reader.BaseStream.Position)throw new InvalidDataException();return reader.ReadBytes(n);}
        Block();int count=reader.ReadInt32();Block();Block();Block();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string family=(bytes[9]==85?Encoding.UTF8:Encoding.GetEncoding(932)).GetString(Block()).TrimEnd('\0');
        for(int i=4;i<count;i++)Block();
        reader.ReadInt32();reader.ReadInt32();int words=reader.ReadInt32();if(words<18||words>1024)return null;
        var v=Enumerable.Range(0,words).Select(_=>reader.ReadUInt16()).ToArray();int screen=v[16];if(screen<320||screen>8192)return null;
        var events=new List<IReadOnlyList<WolfTextCatalog.MapCommand>>();
        WolfTextCatalog.Read(File.ReadAllBytes(common),false,()=>{},observeCommon:events.Add);
        var fonts=new HashSet<int>();double? pixels=null;
        var scaleRows=new Dictionary<(int,int,int),(int Divisor,int Font)>();
        foreach(var commands in events){
            for(int i=0;i<commands.Count;i++){
                var c=commands[i];var z=c.Arguments;
                if(c.Code!=121 || z.Length<4 || z[1]!=9000116 || z[2]<=0 || z[3]!=12288)continue;
                var block=commands.Skip(i+1).TakeWhile(t=>t.Code is not (401 or 499 or 498)).ToArray();
                var set=block.FirstOrDefault(t=>t.Code==250 && t.Arguments.Length>=5 && t.Arguments[3]==65536 && t.Arguments[4]==z[0]);
                var final=block.LastOrDefault(t=>t.Code==121 && t.Arguments.Length>=4 && t.Arguments[0]==9000008);
                if(set is null || final is null || final.Arguments[1] is <8 or >80 || final.Arguments[3]!=0)continue;
                var a=set.Arguments;scaleRows[(a[0],a[1],a[2])]=(z[2],final.Arguments[1]);
            }
        }
        foreach(var commands in events){
            var writes=commands.Where(c=>c.Code==121 && c.Arguments.Length>=4).Select(c=>c.Arguments).ToArray();
            var fontWrites=writes.Where(x=>x[0]==9000008).ToArray();
            if(fontWrites.Length>0 && fontWrites.All(x=>x[1] is >=8 and <=80 && x[3]==0))fonts.Add(fontWrites.Last()[1]);
            var scale=writes.FirstOrDefault(x=>x[1]==9000116 && x[2]>0 && x[3]==12288);
            var origin=writes.FirstOrDefault(x=>x[0]==9000001 && x[3]==8192);
            if(origin!=null)foreach(var read in commands.Where(c=>c.Code==250 && c.Arguments.Length>=5 && c.Arguments[3]==69632 && c.Arguments[4]==origin[2])){
                var a=read.Arguments;
                if(!scaleRows.TryGetValue((a[0],a[1],a[2]),out var setup))continue;
                int unit=screen/setup.Divisor;
                foreach(var window in commands.Where(c=>c.Code==150 && c.Arguments.Length>=11 && c.Arguments[0]==4160 && c.Arguments[2]==6 && c.Arguments[9]==100)){
                    var args=window.Arguments;
                    var width=writes.FirstOrDefault(x=>x[0]==args[3] && x[2]==origin[2] && x[3]==8192);
                    var middle=writes.FirstOrDefault(x=>x[0]==args[7] && x[2]==origin[2] && x[3]==8192);
                    if(width==null || middle==null || unit*middle[1]*2!=screen)continue;
                    double available=Math.Min(screen,unit*(middle[1]+width[1]/2.0))-unit*origin[1];
                    if(available>0){pixels=Math.Min(pixels??available,available);fonts.Add(setup.Font);}
                }
            }
            if(scale==null || origin==null || origin[2]!=scale[0])continue;
            int factor=screen/scale[2], left=origin[1]*factor;
            foreach(var cmd in commands.Where(c=>c.Code==150 && c.Arguments.Length>=11 && c.Arguments[0]==4096 && c.Arguments[2]==5 && c.Arguments[9]==100 && c.Texts.Length==1)){
                string rel=cmd.Texts[0].Replace('/',Path.DirectorySeparatorChar);
                if(Path.IsPathRooted(rel)||rel.Split(Path.DirectorySeparatorChar).Contains(".."))continue;
                string file=Path.Combine(dir,"Data",rel);if(!File.Exists(file))continue;
                var center=writes.FirstOrDefault(x=>x[0]==cmd.Arguments[7]&&x[2]==scale[0]&&x[3]==8192);
                if(center==null)continue;
                using var bitmap=System.Drawing.Image.FromFile(file);
                double width=Math.Min(screen,center[1]*factor+bitmap.Width/2.0)-left;
                if(width>0)pixels=Math.Min(pixels??width,width);
            }
        }
        if(pixels is not >0 || fonts.Count!=1)return null;
        var icons=new Dictionary<int,int>();
        foreach(string file in Directory.EnumerateFiles(basic,"icon*.png")){
            var id=Regex.Match(Path.GetFileName(file),@"^icon(\d{3,4})\.png$",RegexOptions.IgnoreCase);
            if(!id.Success)continue;
            using var bitmap=System.Drawing.Image.FromFile(file);icons[int.Parse(id.Groups[1].Value)]=bitmap.Width;
        }
        return new(pixels.Value,fonts.Single(),ResolveFont(dir,family)){Icons=icons};
    }
    internal static System.Windows.Media.FontFamily ResolveFont(string dir,string family)
    {
        string compact(string value)=>Regex.Replace(value.ToLowerInvariant().Replace("+","plus"),@"[^\p{L}\p{N}]","");
        var fonts=Directory.EnumerateFiles(dir,"*.ttf",SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(dir,"*.otf",SearchOption.AllDirectories));
        var candidates=fonts.ToArray();
        string? file=candidates.FirstOrDefault(f=>compact(Path.GetFileNameWithoutExtension(f))==compact(family));
        if(file is null)foreach(string candidate in candidates){
            try{var glyph=new GlyphTypeface(new Uri(candidate));if(glyph.FamilyNames.Values.Any(n=>compact(n)==compact(family))){file=candidate;break;}}
            catch(Exception e)when(e is IOException or ArgumentException or NotSupportedException){continue;}
        }
        if(file!=null){
            var glyph=new GlyphTypeface(new Uri(file));string actual=glyph.FamilyNames.Values.FirstOrDefault()??family;
            return new System.Windows.Media.FontFamily(new Uri(file), "./#"+actual);
        }
        return new System.Windows.Media.FontFamily(family);
    }
    private static void ReadRpg(string dir,ExperimentalRpgCatalog.Result catalog,Dictionary<string,FixedMessageBounds> output)
    {
        if(Directory.Exists(Path.Combine(dir,"www","data")))dir=Path.Combine(dir,"www");
        string js=Path.Combine(dir,"js"), data=Path.Combine(dir,"data");
        bool mz=catalog.Engine.EndsWith("MZ",StringComparison.Ordinal);
        string prefix=mz?"rmmz_":"rpg_";
        string windows=File.ReadAllText(Path.Combine(js,prefix+"windows.js"));
        string core=File.ReadAllText(Path.Combine(js,prefix+"core.js"));
        using var system=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(data,"System.json")));
        int Number(string text,string pattern) => int.TryParse(Regex.Match(text,pattern).Groups[1].Value,out var n)?n:0;
        var plugins=File.ReadAllText(Path.Combine(js,"plugins.js"));
        foreach(Match m in Regex.Matches(plugins,"\"name\"\\s*:\\s*\"([A-Za-z0-9 _.-]+)\"\\s*,\\s*\"status\"\\s*:\\s*true")){
            string plugin=Path.Combine(js,"plugins",m.Groups[1].Value+".js");
            if(!File.Exists(plugin)||Regex.IsMatch(File.ReadAllText(plugin),@"(?:Window_(?:Message|Base)\s*\.\s*prototype\s*\.\s*(?:windowWidth|newLineX|standardFontSize|standardPadding|resetFontSettings|processNormalCharacter|processNewLine|processEscapeCharacter|startMessage|updatePlacement|updateMessage|drawTextEx|wordWrap\w*)|Scene_Message\.prototype\.messageWindowRect|Graphics\._?boxWidth|SceneManager\._boxWidth)\s*=(?!=)|(?:wordWrap|word_wrap)\s*[:=]\s*true",RegexOptions.IgnoreCase))return;
        }
        int width,padding,size,face,inset=0;string font;
        if(mz){
            if(!system.RootElement.TryGetProperty("advanced",out var advanced)||advanced.ValueKind!=JsonValueKind.Object||
               !advanced.TryGetProperty("uiAreaWidth",out var area)||!advanced.TryGetProperty("fontSize",out var fs)||
               !advanced.TryGetProperty("mainFontFilename",out var fileName)||fileName.ValueKind!=JsonValueKind.String||
               !area.TryGetInt32(out width)||!fs.TryGetInt32(out size))return;
            string objects=File.ReadAllText(Path.Combine(js,prefix+"objects.js")),scenes=File.ReadAllText(Path.Combine(js,prefix+"scenes.js"));
            padding=Number(objects,@"windowPadding\s*=\s*function\s*\(\)\s*\{\s*return\s+(\d+)");if(!Regex.IsMatch(scenes,@"messageWindowRect\s*=\s*function\s*\(\)\s*\{\s*const ww = Graphics\.boxWidth"))return;
            face=Number(File.ReadAllText(Path.Combine(js,prefix+"managers.js")),@"faceWidth\s*=\s*(\d+)");if(face==0 || !windows.Contains("faceExists ? faceWidth",StringComparison.Ordinal))return;
            int spacing=Number(windows,@"const\s+spacing\s*=\s*(\d+)");
            inset=Number(windows,@"faceExists\s*\?\s*faceWidth\s*\+\s*spacing\s*:\s*(\d+)");
            if(spacing<=0||inset<=0)return;
            face+=spacing; font=Path.GetFileNameWithoutExtension(fileName.GetString())??"";
        }else{
            if(!Regex.IsMatch(windows,@"Window_Message\.prototype\.windowWidth\s*=\s*function\s*\(\)\s*\{\s*return Graphics.boxWidth"))return;
            width=Number(File.ReadAllText(Path.Combine(js,prefix+"managers.js")),@"SceneManager\._boxWidth\s*=\s*(\d+)");
            size=Number(windows,@"Window_Base\.prototype\.standardFontSize\s*=\s*function\s*\(\)\s*\{\s*return\s+(\d+)");
            padding=Number(windows,@"Window_Base\.prototype\.standardPadding\s*=\s*function\s*\(\)\s*\{\s*return\s+(\d+)");
            face=Number(windows,@"faceName\(\)\s*===\s*''\s*\?\s*0\s*:\s*(\d+)");if(face==0)return;
            string css=File.ReadAllText(Path.Combine(dir,"fonts","gamefont.css"));
            font=Path.GetFileNameWithoutExtension(Regex.Match(css,@"url\(['""]?([^)'"";]+)").Groups[1].Value);
        }
        if(width<=face+2*padding||padding<=0||size<=0||string.IsNullOrEmpty(font))return;
        var family=ResolveFont(dir,font);var normal=new FixedMessageBounds(width-2*padding-inset,size,family){DisplayWraps=true};var portrait=normal with{Pixels=width-2*padding-face};
        void Walk(JsonElement node){
            if(node.ValueKind==JsonValueKind.Object){foreach(var prop in node.EnumerateObject())Walk(prop.Value);return;}
            if(node.ValueKind!=JsonValueKind.Array)return;
            FixedMessageBounds? active=null;
            foreach(var child in node.EnumerateArray()){
                if(child.ValueKind!=JsonValueKind.Object||!child.TryGetProperty("code",out var c)||!child.TryGetProperty("parameters",out var p)){Walk(child);continue;}
                if(c.GetInt32()==101&&p.GetArrayLength()>0)active=string.IsNullOrEmpty(p[0].GetString())?normal:portrait;
                else if(c.GetInt32()==401 && active!=null && p.GetArrayLength()>0 && p[0].GetString() is {} s && !s.Contains('\\')){
                    if(!output.TryGetValue(s,out var old)||old.Pixels>active.Pixels)output[s]=active;
                }else active=null;
            }
        }
        foreach(var file in Directory.EnumerateFiles(data,"*.json").Where(f=>Regex.IsMatch(Path.GetFileName(f),@"^(Map\d+|CommonEvents|Troops)\.json$"))){
            using var document=JsonDocument.Parse(File.ReadAllBytes(file));Walk(document.RootElement);
        }
    }
}
