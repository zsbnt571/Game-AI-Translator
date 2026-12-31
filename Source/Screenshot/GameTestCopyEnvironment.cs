using System.Diagnostics;
namespace ScreenshotTranslationUiTester;

internal static class GameTestCopyEnvironment
{
    internal const string Marker=".fusion-test-copy";
    internal static void Apply(ProcessStartInfo info,bool renpy=false,bool browser=false,string? kiriEngine=null)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(info.FileName))!;
        // Unreal's actual process is in Project/Binaries/Win64. Only a test
        // host can explicitly supply the parent containing the copy marker.
        if(AppContext.GetData("Fusion.QuietFixtureRoot") is string marked)
        {
            marked=Path.GetFullPath(marked);
            string nested=Path.GetRelativePath(marked,root);
            if(Path.IsPathRooted(nested)||nested.Split(Path.DirectorySeparatorChar).Contains("..")||
               !File.Exists(Path.Combine(marked,Marker)))
                throw new IOException("测试进程与副本不匹配，未启动。");
            root=marked;
        }
        string marker=Path.Combine(root,Marker);
        if(!File.Exists(marker))return;
        if(new FileInfo(marker).Length>128||File.ReadAllText(marker).Trim()!="FusionTranslationTestCopy/1")throw new IOException("测试副本标记无效。");
        string data=Path.Combine(root,".fusion-test-data");
        for(string? part=data;part is not null;part=Path.GetDirectoryName(part))
            if((Directory.Exists(part)||File.Exists(part))&&(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("测试数据目录包含链接，未启动。");
        info.UseShellExecute=false;
        if(AppContext.GetData("Fusion.QuietFixture") is string engine)
        {
            info.Environment["SDL_AUDIODRIVER"]="dummy";
            if(renpy)info.Environment["RENPY_DISABLE_SOUND"]="1";
            if(info.Arguments.Length==0)
            {
                if(engine is "unity-mono" or "unity-il2cpp")
                {
                    info.ArgumentList.Add("-noaudio");
                    info.ArgumentList.Add("-logFile");info.ArgumentList.Add(Path.Combine(data,"Player.log"));
                }
                if(engine=="unreal")
                {
                    info.ArgumentList.Add("-nosound");
                    info.ArgumentList.Add("-SaveToUserDir");
                    info.ArgumentList.Add("-UserDir="+data);
                }
                if(engine is "godot3" or "godot4")
                {info.ArgumentList.Add("--audio-driver");info.ArgumentList.Add("Dummy");}
                if(engine is "electron" or "tyrano"&&!browser)info.ArgumentList.Add("--mute-audio");
            }
        }
        foreach(string key in new[]{"APPDATA","LOCALAPPDATA","TEMP","TMP","RENPY_MULTIPERSISTENT"})
        {string path=Path.Combine(data,key);Directory.CreateDirectory(path);info.Environment[key]=path;}
        // NW.js may resolve the profile through Windows known folders even when
        // LOCALAPPDATA points to the copy. This switch only belongs to marked tests.
        if(browser)
        {
            string profile=Path.Combine(data,"web-profile");
            if((File.Exists(profile)||Directory.Exists(profile))&&(File.GetAttributes(profile)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("测试数据目录包含链接，未启动。");
            Directory.CreateDirectory(profile);
            info.ArgumentList.Add("--user-data-dir="+profile);
            info.ArgumentList.Add("--mute-audio");
        }
        // TVP can resolve its save folder through the Windows shell even
        // when APPDATA is redirected. A marked copy must use its own KAG data.
        if(kiriEngine!=null)
        {
            string kag=Path.Combine(data,"kag");
            if((Directory.Exists(kag)||File.Exists(kag))&&(File.GetAttributes(kag)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("测试数据目录包含链接，未启动。");
            Directory.CreateDirectory(kag);
            info.ArgumentList.Add(kiriEngine=="KiriKiri 2"
                ?@"-datapath=$(exepath)\.fusion-test-data\kag"
                :"-datapath="+kag.Replace('\\','/'));
        }
        if(renpy)
        {
            string saves=Path.Combine(data,"saves");Directory.CreateDirectory(saves);
            info.ArgumentList.Add("--savedir");info.ArgumentList.Add(saves);
        }
    }
}
