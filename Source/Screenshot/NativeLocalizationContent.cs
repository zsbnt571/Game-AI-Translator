using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AssetsTools.NET.Extra;

namespace ScreenshotTranslationUiTester;

internal static class NativeLocalizationContent
{
    private static readonly UTF8Encoding Utf8 = new(false,true);
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        {"node_modules","renpy","__MACOSX","BepInEx","Mods","Managed","logs","lib","wwwroot","third_party",".git","addons","packages"};
    private static readonly Regex LocaleMarker = new(@"^(?:[a-z]{2,3}(?:[-_][A-Za-z]{2,4})?|English|Japanese|French|Spanish|German|Russian|Portuguese|Italian|Korean|Chinese(?:[_ -](?:Simplified|Traditional))?|(?:Simplified|Traditional)[_ -]?Chinese|schinese|tchinese|日本語|简体中文|繁體中文|한국어)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static string Marker(string value) => value.Length<=32 && LocaleMarker.IsMatch(value.Trim()) ? GameNativeLocalization.Locale(value.Trim()) : "";
    private static bool LongProse(string text,string locale)
    {
        if(text.Length is <8 or >3000 || text.Contains('\0') || text.Any(c=>char.IsControl(c)&&!char.IsWhiteSpace(c)) ||
            GameResourcePath.IsFile(text) || !text.Any(char.IsLetter))return false;
        string lang=locale.Split('-')[0];
        if(lang=="zh")return text.Count(c=>c is >= '\u3400' and <= '\u9fff')>=7 &&
            !text.Any(c=>c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af')&&
            TranslationLanguagePolicy.ChineseTextScript(text)!=(locale=="zh-Hant"?"Hans":"Hant");
        return TranslationLanguagePolicy.Languages(text).SetEquals([lang]) && text.Count(char.IsLetter)>=8;
    }
    internal static string Find(string exe,string locale)
    {
        string? root=Path.GetDirectoryName(exe);
        if(root is null||!Directory.Exists(root))return "";
        string data=Path.Combine(root,Path.GetFileNameWithoutExtension(exe)+"_Data");
        if(Directory.Exists(data))
        {
            string external="";
            UnityLocaleFiles.Read(root,default,pack=>
            {
                if(UnityLocaleFiles.HasText(pack))external=Path.GetRelativePath(root,pack.Path);
            },_=>{},locale);
            if(external.Length>0)return external;
        }
        // Pairs in author-provided text tables are evidence; third-party tools and
        // code, binaries, DLL resources and arbitrary Han bytes in textures are not.
        foreach(string file in TableFiles(root,0))
        {
            try{if(HasTable(file,locale))return Path.GetRelativePath(root,file);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DecoderFallbackException or JsonException or XmlException or ArgumentException){}
        }
        if(Directory.Exists(data))foreach(var path in Directory.EnumerateFiles(data,"*.assets").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
        {
            var manager=new AssetsManager();
            try
            {
                var instance=manager.LoadAssetsFile(path,false);
                var localizedRows=new HashSet<string>(StringComparer.Ordinal);
                foreach(var asset in instance.file.AssetInfos)
                {
                    if(asset.TypeId is not (49 or 114) || asset.ByteSize is <256 or >128*1024*1024)continue;
                    instance.file.Reader.Position=asset.GetAbsoluteByteOffset(instance.file);
                    byte[] bytes=instance.file.Reader.ReadBytes((int)asset.ByteSize);
                    if(HasSerializedTable(bytes,locale,instance.file.Header.Endianness,localizedRows))
                        return Path.GetRelativePath(root,path)+" #"+asset.PathId;
                }
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or OverflowException or EndOfStreamException or NotSupportedException){}
            finally{manager.UnloadAll();}
        }
        return "";
    }
    private static IEnumerable<string> TableFiles(string dir,int depth)
    {
        var scan=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
        foreach(var path in Directory.EnumerateFiles(dir,"*",scan))
        {
            var ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext is not (".csv" or ".json" or ".xml" or ".po"))continue;
            if(ext!=".po"&&!Regex.IsMatch(Path.GetFileNameWithoutExtension(path),@"^(msg[_-]\d+|[a-z]{2}([-_][\w]{2,4})?)$|locali[sz]|translat|language|stringtable|dictionary|dialogue|messages",RegexOptions.IgnoreCase)&&
                !Regex.IsMatch(dir,@"[/\\](locales?|translations?|languages?|i18n)([/\\]|$)",RegexOptions.IgnoreCase))continue;
            if(new FileInfo(path).Length is >30 and <32*1024*1024)yield return path;
        }
        if(depth>=4)yield break;
        foreach(string child in Directory.EnumerateDirectories(dir,"*",scan))
            if(!Skip.Contains(Path.GetFileName(child)))
                foreach(string path in TableFiles(child,depth+1))yield return path;
    }
    private static bool HasTable(string file,string locale)
    {
        var ext=Path.GetExtension(file).ToLowerInvariant();
        var rows=new HashSet<string>(StringComparer.Ordinal);bool marked=Marker(Path.GetFileNameWithoutExtension(file))==locale;
        string input=File.ReadAllText(file,Utf8);
        void Add(string value){if(rows.Count<32 && LongProse(value,locale))rows.Add(value);}
        if(ext==".json"){
            using var doc=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=48});Walk(doc.RootElement);
            void Walk(JsonElement e){
                if(rows.Count>=24)return;
                if(e.ValueKind==JsonValueKind.String){string s=e.GetString()!;if(Marker(s)==locale)marked=true;else Add(s);}
                else if(e.ValueKind==JsonValueKind.Array)foreach(var child in e.EnumerateArray())Walk(child);
                else if(e.ValueKind==JsonValueKind.Object)foreach(var p in e.EnumerateObject()){if(Marker(p.Name)==locale)marked=true;Walk(p.Value);}
            }
        }else if(ext==".xml"){
            var xml=XDocument.Parse(input);foreach(var el in xml.Descendants()){if(!el.HasElements)Add(el.Value); if(el.Attributes().Any(a=>Marker(a.Value)==locale)||Marker(el.Name.LocalName)==locale)marked=true;}
        }else if(ext==".po"){
            marked|=Regex.Matches(input,@"(?im)^""Language:\s*([^\s\\\""]+)").Any(m=>Marker(m.Groups[1].Value)==locale);
            foreach(Match m in Regex.Matches(input,"(?m)^msgstr(?:\\[\\d+\\])?\\s+\"(.+)\""))Add(m.Groups[1].Value);
        }else{
            foreach(var line in input.Split('\n'))foreach(var cell in line.Split([',','\t',';'])){var t=cell.Trim(' ','\r','"');if(Marker(t)==locale)marked=true;else Add(t);}
        }
        return rows.Count>=(marked?3:18);
    }
    internal static bool HasSerializedTable(byte[] contents,string locale,bool bigEndian,HashSet<string>? localizedRows=null)
    {
        var rows=new HashSet<string>(StringComparer.Ordinal); bool marked=false, other=false;string current="";
        for(int i=0;i<=contents.Length-4;i+=4)
        {
            var prefix=contents.AsSpan(i,4);
            int count=bigEndian?BinaryPrimitives.ReadInt32BigEndian(prefix):BinaryPrimitives.ReadInt32LittleEndian(prefix);
            if(count<2||count>8192||count>contents.Length-i-4)continue;
            var slice=contents.AsSpan(i+4,count);if(slice.Contains((byte)0))continue;
            string s;try{s=Utf8.GetString(slice);}catch(DecoderFallbackException){continue;}
            if(s.Any(c=>char.IsControl(c)&&!char.IsWhiteSpace(c)))continue;
            string marker=Marker(s);
            if(marker==locale){marked=true;current=locale;}
            else if(marker.Length>0&&marker!="und-declared"){other=true;current=marker;}
            else if(rows.Count<24 && LongProse(s,locale))
            {
                rows.Add(s);
                if(current==locale && other && localizedRows is not null)
                {
                    localizedRows.Add(s);
                    if(localizedRows.Count>=6)return true;
                }
            }
            // A language field plus human-language content (or a substantial
            // block of target prose in a multilingual table) identifies the pack.
            if(marked && rows.Count>=6 || other && rows.Count>=24)return true;
            i+=((count+3)&~3);
        }
        return false;
    }
}
