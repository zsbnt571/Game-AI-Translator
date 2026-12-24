using System.Text;
namespace ScreenshotTranslationUiTester;

// Identification only. An engine signature is not an embedded translation adapter.
internal static class AdditionalEngineDetection179
{
    internal const string Details="已识别引擎；尚无资源提取或内嵌翻译接入，可使用屏幕实时翻译。";
    internal static string? Detect(string exe)
    {
        try
        {
            string root=Path.GetDirectoryName(exe)!;
            bool visionaire=Directory.EnumerateFiles(root,"*.vis").Any()||File.Exists(Path.Combine(root,"config.ini"));
            bool raylib=BenxStoryCatalog180.CanRead(exe);
            if(!visionaire&&!raylib)return null;
            var info=new FileInfo(exe);if(info.Length<1024||info.Length>128*1024*1024||info.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            // Bounded streaming search, with overlap so a marker spanning blocks
            // remains detectable. Never load or run the selected program.
            string[] markers=["Visionaire.TVisionaireObject","www.visionaire-studio.net","Initializing raylib %s","Supported raylib modules:"];
            var found=new bool[markers.Length];var bytes=new byte[65536+128];int carry=0;
            using var stream=File.OpenRead(exe);int count;
            while((count=stream.Read(bytes,carry,65536))>0)
            {
                int length=carry+count;string text=Encoding.ASCII.GetString(bytes,0,length);
                for(int i=0;i<markers.Length;i++)found[i]|=text.Contains(markers[i],StringComparison.Ordinal);
                if(visionaire&&found[0]&&found[1])return "Visionaire Studio";
                if(raylib&&found[2]&&found[3])return "raylib";
                carry=Math.Min(128,length);Buffer.BlockCopy(bytes,length-carry,bytes,0,carry);
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return null;
    }
}
