using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection.PortableExecutable;
using System.Text;

namespace ScreenshotTranslationUiTester;

// A Japanese UI resource alone is common even in Unicode and translated games.
// The default is only for the older, paired KAG and TextRender layout tested
// with a 936 system locale. The saved checkbox always has the final say.
internal static class KiriLocaleHint
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern uint VerLanguageName(uint language,StringBuilder result,uint capacity);
    private static readonly string[] LegacyParts=["KAGParserEx.dll","k2compat.dll","textrender.dll"];
    private static readonly ConcurrentDictionary<string,(long At,bool Match)> Recent=new(StringComparer.OrdinalIgnoreCase);

    internal static bool SafePath(string path)
    {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal))return false;
        try
        {
            var encoding=CodePagesEncodingProvider.Instance.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            return encoding!=null&&encoding.GetString(encoding.GetBytes(path))==path;
        }
        catch(ArgumentException){return false;}
    }

    internal static bool Match(uint acp,string exe,Func<string,bool> file,Func<string,bool> japanese)
    {
        if(acp!=936||!SafePath(exe))return false;
        var root=Path.GetDirectoryName(exe)!;
        var plugins=Path.Combine(root,"plugin");
        if(file(Path.Combine(plugins,"getLangName.dll"))||file(Path.Combine(plugins,"krkrsteam.dll")))return false;
        bool Pair(string path)=>file(path)&&file(path+".sig");
        if(!Pair(exe)||!Pair(Path.Combine(root,"data.xp3"))||
            !LegacyParts.All(part=>Pair(Path.Combine(plugins,part))))return false;
        return japanese(exe)&&japanese(Path.Combine(plugins,"textrender.dll"));
    }

    // The original TVP2 core can draw Unicode dialogue and still rely on
    // the ANSI code page for native confirmation dialogs. Keep the launcher
    // optional and limit the default to an attached Japanese x86 KAG project.
    internal static bool NativeDialog(string? adapter,string? engine,uint acp,Machine machine,
        bool japanese,bool attached,bool platform,bool translating)=>
        adapter==KiriLivePatch.Id&&engine=="KiriKiri 2"&&acp==936&&machine==Machine.I386&&
        japanese&&attached&&!platform&&translating;
    private static readonly ConcurrentDictionary<string,(long At,bool Match)> Dialogs=new(StringComparer.OrdinalIgnoreCase);
    internal static bool Legacy(GameInfo game,uint acp,bool refresh)
    {
        if(game.AdapterId!=KiriLivePatch.Id||game.Engine!="KiriKiri 2"||acp!=936)return false;
        string exe=game.ExePath;
        long now=Environment.TickCount64;
        if(!refresh&&Dialogs.TryGetValue(exe,out var memo)&&now-memo.At<3000)return memo.Match;
        bool match=false;
        try
        {
            if(!SafePath(exe)||!File.Exists(exe)||File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint))return false;
            string dir=Path.GetDirectoryName(exe)!;
            if(File.Exists(Path.Combine(dir,"plugin","getLangName.dll"))||
               KiriScenario.LayoutVersion(exe)!="KiriKiri 2"||KiriScenario.Signed(dir))return false;
            var language=new StringBuilder(256);
            bool japanese=VerLanguageName(0x0411,language,256)>0&&FileVersionInfo.GetVersionInfo(exe).Language==language.ToString();
            using var input=File.OpenRead(exe);
            using var pe=new PEReader(input);
            match=!pe.PEHeaders.IsDll&&japanese&&NativeDialog(game.AdapterId,game.Engine,acp,
                pe.PEHeaders.CoffHeader.Machine,japanese,KiriArchive.AttachedOffset(exe)>0,false,true);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or
            System.ComponentModel.Win32Exception or BadImageFormatException or InvalidDataException or OverflowException){}
        if(Dialogs.Count<256||Dialogs.ContainsKey(exe))Dialogs[exe]=(now,match);
        return match;
    }

    // Never open an archive, load a DLL, or start a game to infer the default.
    // Recheck the actual files just before launch even if the UI recently read them.
    internal static bool Suggest(GameInfo game,uint acp,bool refresh)
    {
        if(game.AdapterId!=GalRuntime.Kiri||game.Engine!="KiriKiri Z"||acp!=936)return false;
        var exe=game.ExePath;
        long now=Environment.TickCount64;
        if(!refresh&&Recent.TryGetValue(exe,out var memo)&&now-memo.At<3000)return memo.Match;
        bool match=false;
        try
        {
            var language=new StringBuilder(256);
            bool JapaneseResource(string path)=>FileVersionInfo.GetVersionInfo(path).Language==language.ToString();
            static bool Regular(string path)=>File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
            if(!SafePath(exe))return false;
            string folder=Path.Combine(Path.GetDirectoryName(exe)!,"plugin");
            if(Directory.Exists(folder)&&(File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0&&
                VerLanguageName(0x0411,language,256)>0)
                match=Match(acp,exe,Regular,JapaneseResource);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or BadImageFormatException){}
        if(Recent.Count<256||Recent.ContainsKey(exe))Recent[exe]=(now,match);
        return match;
    }
}
