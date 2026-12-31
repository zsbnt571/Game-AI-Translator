using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class ArtemisScenario
{
    // Older distributions can boot plain IET from the archive root without
    // first.iet or a tag_filter script. The PF number alone proves neither.
    private const string SetupName="fusion_dialogue.iet";
    private const string SetupFunction="fusionRegisterPrint";
    private const string CallSetup="[call file=\"fusion_dialogue\" label=\"setup\"]";
    private static readonly Regex RootFile=new(@"\A[a-zA-Z0-9_-]{1,96}\.[iI][eE][tT]\z",RegexOptions.CultureInvariant);
    // The volume index intentionally retains all system resources. Pictures,
    // audio and thumbnail databases do not install a second script runtime.
    private static bool AncillaryAsset(Member member)=>member.Name.StartsWith("system/",StringComparison.OrdinalIgnoreCase)&&
        Path.GetExtension(member.Name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".db" or ".ogg" or ".wav";
    private static bool PossibleRoot(Layout layout)=>layout.Format is "pf2" or "pf6"&&layout.Has("system.ini")&&
        layout.Scripts.All(f=>!f.Name.Contains('/')||AncillaryAsset(f));
    private static string WindowsBoot(byte[] bytes)
    {
        if(bytes.Length is 0 or >1048576)throw new InvalidDataException();
        string? value=null;
        bool windows=false,seen=false;
        foreach(string raw in Decode(bytes,out _,true).Split('\n'))
        {
            var line=raw.Trim();
            if(line.Length==0||line[0] is ';' or '#'||line.StartsWith("//",StringComparison.Ordinal))continue;
            if(line[0]=='[')
            {
                if(!line.EndsWith(']'))throw new InvalidDataException();
                windows=line.Equals("[WINDOWS]",StringComparison.OrdinalIgnoreCase);
                if(windows&&seen)throw new InvalidDataException();
                seen|=windows;
                continue;
            }
            if(!windows)continue;
            int sep=line.IndexOf('=');
            if(sep<=0)throw new InvalidDataException();
            if(!line[..sep].Trim().Equals("BOOT",StringComparison.OrdinalIgnoreCase))continue;
            if(value!=null||!RootFile.IsMatch(value=line[(sep+1)..].Trim()))throw new InvalidDataException();
        }
        return value??throw new InvalidDataException();
    }
    // Reuse a complete comment-only separator before any code. Preserve
    // offsets, line numbers, labels and the original script's encoding.
    internal static byte[] WithSetup(byte[] boot)
    {
        var head=Japanese().GetString(boot);
        int pos=0;
        bool caption=false;
        foreach(var part in head.Split('\n',65))
        {
            var line=part.TrimEnd('\r');
            if(pos>16384||line.Length>2048)break;
            if(line.Length>=CallSetup.Length+2&&line.StartsWith("//",StringComparison.Ordinal)&&
               line.Skip(2).All(c=>c is ' ' or '-' or '=' or '_'))
            {
                int offset=Japanese().GetByteCount(head.AsSpan(0,pos));
                var original=Encoding.ASCII.GetBytes(line);
                if(!boot.AsSpan(offset,line.Length).SequenceEqual(original))break;
                byte[] copy=boot.ToArray();
                Encoding.ASCII.GetBytes((CallSetup+"//").PadRight(line.Length,'-'),copy.AsSpan(offset));
                return copy;
            }
            if(!string.IsNullOrWhiteSpace(line)&&!line.TrimStart().StartsWith("//",StringComparison.Ordinal))
            {
                if(caption||!Regex.IsMatch(line,"^\\s*\\[\\s*caption\\s+data=\"[^\"\\[\\]\\r\\n]+\"\\s*\\]\\s*$",RegexOptions.CultureInvariant))break;
                caption=true;
            }
            pos+=part.Length+1;
        }
        throw new InvalidDataException();
    }
    // Only standalone commands from active IET code count as evidence.
    // A tag in a disabled example or a Lua string cannot establish support.
    private static readonly Regex OpaqueRootTag=new(@"\[\s*(ignore|script|macro)(?=[\s\]])",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    private static readonly Regex LuaLongString=new(@"\[=*\[",RegexOptions.CultureInvariant);
    private static bool RootEvidence(string text,bool font)
    {
        var calls=new HashSet<string>(StringComparer.Ordinal);
        var definitions=new HashSet<string>(StringComparer.Ordinal);
        string? handler=null,hidden=null;
        bool lua=false,tag=false,ended=false,comment=false;
        foreach(var raw in text.Split('\n'))
        {
            string line=raw.Trim();
            if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal)||line[0]==';')continue;
            if(comment||line.Contains("/*",StringComparison.Ordinal))
            {
                comment=!line.Contains("*/",StringComparison.Ordinal);
                continue;
            }
            if(hidden!=null)
            {
                if(OpaqueRootTag.IsMatch(line))return false;
                if(line.Equals(hidden,StringComparison.OrdinalIgnoreCase))hidden=null;
                continue;
            }
            if(!lua)
            {
                var open=OpaqueRootTag.Match(line);
                if(open.Success)
                {
                    hidden="[/"+open.Groups[1].Value+"]";
                    if(line.Contains(hidden,StringComparison.OrdinalIgnoreCase))hidden=null;
                    continue;
                }
                if(line=="[lua]"){lua=true;handler=null;tag=ended=false;continue;}
                if(line=="[/lua]")return false;
                if(font&&line=="[fontinit]")return true;
                if(line.StartsWith("[calllua function=\"",StringComparison.Ordinal)&&line.EndsWith("\"]",StringComparison.Ordinal)&&line.Length>21)
                    calls.Add(line[19..^2]);
                continue;
            }
            if(line=="[lua]"||LuaLongString.IsMatch(line)||line.EndsWith('\\'))return false;
            if(line=="[/lua]")
            {
                if(tag&&ended&&handler!=null&&!definitions.Add(handler))return false;
                lua=false;
                continue;
            }
            if(line.StartsWith("--",StringComparison.Ordinal))continue;
            if(line.StartsWith("function ",StringComparison.Ordinal)&&line.EndsWith("(e)",StringComparison.Ordinal)&&line.Length>12)
            {
                if(handler!=null)return false;
                handler=line[9..^3];
                if(char.IsAsciiDigit(handler[0])||!handler.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'))return false;
                continue;
            }
            if(handler==null||ended)return false;
            if(line.StartsWith("e:tag{",StringComparison.Ordinal)&&line.EndsWith('}'))tag=true;
            if(line=="end")ended=true;
        }
        return !font&&!lua&&!comment&&hidden==null&&definitions.Overlaps(calls);
    }
    internal static string SetupScript(string channel)
    {
        if(!channel.StartsWith("FusionArt-",StringComparison.Ordinal)||!Guid.TryParseExact(channel[10..],"N",out _))throw new InvalidDataException();
        var bridge=FilterBody.Replace("$CHANNEL",channel,StringComparison.Ordinal)
            .Replace("^scenario/.+%.iet$","^[%w_%-]+%.iet$",StringComparison.Ordinal);
        return ("*setup\n[lua]\nfunction "+SetupFunction+"(e)\n"+
            "    if type(e.setTagFilter)~='function' or type(e.tag)~='function' then return end\n"+
            "    local tagFilters={}\n"+bridge+"\n"+
            "    local ok,accepted=pcall(function() return e:setTagFilter(tagFilters) end)\n"+
            "    if ok and accepted~=false then pcall(query,\"\") end\n"+
            "end\nend\n[/lua]\n[calllua function=\""+SetupFunction+"\"]\n[return]\n")
            .Replace("\r\n","\n",StringComparison.Ordinal).Replace("\n","\r\n",StringComparison.Ordinal);
    }
    private static Dictionary<string,byte[]> RootOverlay(GameInfo game,Layout layout,LivePlan? plan)
    {
        if(!PossibleRoot(layout)||layout.Volumes!=1||layout.Has(SetupName)||layout.Has(Font))throw new InvalidDataException();
        var config=layout.Scripts.SingleOrDefault(f=>f.Name=="system.ini")??throw new InvalidDataException();
        if(config.Size>1048576)throw new InvalidDataException();
        string path=GameMakerGameAdapter.InGame(game.ExePath,config.Name);
        string entry=WindowsBoot(config.Read());
        if(Directory.Exists(path)||File.Exists(path)&&(!Regular(path)||new FileInfo(path).Length>1048576||
           !entry.Equals(WindowsBoot(File.ReadAllBytes(path)),StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException();
        string root=Path.GetDirectoryName(path)!;
        foreach(var item in Directory.EnumerateFileSystemEntries(root))
        {
            if(Path.GetExtension(item).ToLowerInvariant() is ".iet" or ".lua" or ".asb" or ".ast")throw new InvalidDataException();
        }
        foreach(string asset in new[]{SetupName,Font})
        {
            string target=GameMakerGameAdapter.InGame(game.ExePath,asset);
            if(File.Exists(target)||Directory.Exists(target))throw new InvalidDataException();
        }
        var scripts=layout.Scenarios();
        if(scripts.Length<2||scripts.Length+1+layout.Scripts.Count(AncillaryAsset)!=layout.Scripts.Length)throw new InvalidDataException();
        var codec=Japanese();
        bool valid=false,hasApi=false;
        byte[]? startup=null;
        foreach(var file in scripts)
        {
            if(!RootFile.IsMatch(LooseName(file.Name)))throw new InvalidDataException();
            var data=file.Read();
            string text=Decode(data,out string sourceEncoding,true);
            if(sourceEncoding=="utf-16le"||!codec.GetBytes(text).AsSpan().SequenceEqual(data)||
               text.Contains("setTagFilter",StringComparison.OrdinalIgnoreCase)||text.Contains("FusionArt-",StringComparison.Ordinal)||
               text.Contains(SetupFunction,StringComparison.OrdinalIgnoreCase)||text.Contains("fusion_dialogue",StringComparison.OrdinalIgnoreCase)||
               text.Contains("dofile",StringComparison.Ordinal)||text.Contains("loadfile",StringComparison.Ordinal))
                throw new InvalidDataException();
            if(file.Name.Equals(entry,StringComparison.OrdinalIgnoreCase))
            {
                if(!RootEvidence(text,true))throw new InvalidDataException();
                startup=WithSetup(data);
            }
            if(!hasApi&&text.Contains("[calllua",StringComparison.Ordinal)&&!text.Contains("/*",StringComparison.Ordinal)&&
                !text.Contains("--[",StringComparison.Ordinal))hasApi=RootEvidence(text,false);
            valid|=CollectLiteral(file.Name,text,plan);
        }
        if(startup==null||!hasApi||!valid)throw new InvalidDataException();
        return new(StringComparer.OrdinalIgnoreCase){
            [entry]=startup,[SetupName]=Encoding.ASCII.GetBytes(SetupScript(plan?.Channel??"FusionArt-"+Guid.Empty.ToString("N")))};
    }
}
