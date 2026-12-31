using System.Diagnostics;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal sealed record ImportSidecar(string Exe,string Main,string Reason,bool Alternate=false);

internal static class ImportStructure
{
    private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    private static bool Has(string folder,string file)=>File.Exists(Path.Combine(folder,file));
    internal static bool OwnData(string exe)
    {
        string folder=Path.GetDirectoryName(exe)!,name=Path.GetFileNameWithoutExtension(exe);
        return File.Exists(Path.ChangeExtension(exe,".pck")) || Directory.Exists(Path.Combine(folder,name+"_Data")) ||
            Has(folder,name+".py") && Directory.Exists(Path.Combine(folder,"game")) ||
            Has(folder,name+".ini") && Directory.Exists(Path.Combine(folder,"Data"));
    }

    // Tool names alone are not evidence. Require a matching resource layout and a
    // separate main executable in the same scan. Never hide explicitly picked files.
    internal static ImportSidecar? Identify(string path,IReadOnlySet<string> available)
    {
        try
        {
            if(!available.Contains(path)||!File.Exists(path)||OwnData(path))return null;
            var dir=Path.GetDirectoryName(path)!;
            var name=Path.GetFileName(path);
            var parent=Path.GetDirectoryName(dir);
            string? Unique(string root,Func<string,bool> match)
            {
                var candidates=available.Where(x=>!Same.Equals(path,x)&&Same.Equals(Path.GetDirectoryName(x),root)
                    &&File.Exists(x)&&match(x)).Take(2).ToArray();
                return candidates.Length==1?candidates[0]:null;
            }
            // Launchers installed by third-party localizers coexist with a
            // normal game. Keep explicit selections, unrelated names and any
            // executable that owns a separate game.
            if(Same.Equals(name,"MTool_Game.exe")||Same.Equals(name,"MTool_Config.exe"))
            {
                string? main=Has(dir,"MTool_Game.lib")&&Has(dir,"libcocos2d.dll")?"player.exe":
                    (Has(dir,"MTool_Config.exe")&&Has(dir,"MTool_Game.exe")&&Has(dir,"Game.ini")&&
                     (Has(dir,"GuruGuruSMF4.dll_mtoolbak")||Directory.Exists(Path.Combine(dir,"Save_MTool"))))?"Game.exe":null;
                if(main is not null&&available.Contains(Path.Combine(dir,main))&&Has(dir,main))
                    return new(path,Path.Combine(dir,main),"汉化工具的辅助入口",true);
            }
            if(parent!=null&&Same.Equals(Path.GetFileName(dir),"data")&&Has(dir,"bakinengine.dll")&&
                (Same.Equals(name,"bakinplayer.exe")||Same.Equals(name,"MtoolBakinPlayerWrapper.exe"))&&
                Unique(parent,x=>YukarGameAdapter.Detect(x) is {} layout&&Same.Equals(layout.Directory,dir)) is {} launcher)
                return new(path,launcher,"Bakin 播放器",true);
            if(name.EndsWith(".console.exe",StringComparison.OrdinalIgnoreCase))
            {
                var main=Path.Combine(dir,name[..^12]+".exe");
                if(available.Contains(main)&&File.Exists(main)&&File.Exists(Path.ChangeExtension(main,".pck"))
                    &&Same.Equals(FileVersionInfo.GetVersionInfo(path).ProductName,"Godot Engine (Console)")
                    &&Same.Equals(FileVersionInfo.GetVersionInfo(main).ProductName,"Godot Engine"))
                    return new(path,main,"Godot 控制台入口",true);
            }
            if(Has(dir,"yscfg.dat"))
            {
                var info=FileVersionInfo.GetVersionInfo(path);
                if(Same.Equals(info.OriginalFilename,"yscfg.exe")&&Same.Equals(info.FileDescription,"YU-RIS Configuration")
                    &&Unique(dir,x=>Same.Equals(FileVersionInfo.GetVersionInfo(x).ProductName,"YU-RIS Script Engine")) is {} engine)
                    return new(path,engine,"YU-RIS 配置工具");
            }
            if(parent!=null&&Same.Equals(name,"gmlive-server.exe")&&Same.Equals(Path.GetFileName(dir),"GMLive")
                &&Has(dir,"gmlive-server.n")&&Has(dir,"neko.dll")&&Has(parent,"data.win")
                &&!Has(dir,"data.win")&&Unique(parent,_=>true) is {} gm)
                return new(path,gm,"GMLive 开发服务器");

            static bool Script(string folder)=>Has(folder,"nscript.dat")&&Has(folder,"arc.nsa");
            static bool Alternative(string file)=>Regex.IsMatch(Path.GetFileName(file),@"^old_.+_NOWORDWRAP\.exe$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(Alternative(path)&&Script(dir)&&Has(dir,"NSFont.dll"))
            {
                string main=Path.Combine(dir,name[4..^"_NOWORDWRAP.exe".Length]+".exe");
                if(available.Contains(main)&&File.Exists(main)&&!OwnData(main))
                {
                    var left=new FileInfo(path).Length;
                    var right=new FileInfo(main).Length;
                    if(left>0 && Math.Abs(left-right)<left/20)return new(path,main,"同一剧本的旧版无换行入口",true);
                }
            }
            if(parent==null)return null;
            string? mods=Same.Equals(Path.GetFileName(dir),"mod")?dir:Same.Equals(Path.GetFileName(parent),"mod")?parent:null;
            if(mods==null || Path.GetDirectoryName(mods) is not {} root || !Script(root) ||
                !Has(mods,"list.ini")||!Has(mods,"monadd.exe")||!Has(mods,"mod_scenario_cvt.exe"))return null;
            if(Script(dir)||Has(dir,"data.win")||Has(dir,"package.json")||Directory.Exists(Path.Combine(dir,"renpy"))
                ||Directory.Exists(Path.Combine(dir,"www"))||Has(dir,"Game.ini"))return null;
            bool tool=Same.Equals(name,"mod_scenario_cvt.exe") ||
                Same.Equals(name,"monadd.exe")&&Same.Equals(dir,mods)&&Has(mods,"monadd_readme.txt") ||
                Same.Equals(name,"mon_labo_convert.exe")&&!Same.Equals(dir,mods)&&Has(dir,"story.ini")&&Has(dir,"story.txt");
            if(tool&&Unique(root,x=>!Alternative(x)&&!OwnData(x)) is {} owner)
                return new(path,owner,"MOD 剧情工具");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException){ }
        return null;
    }
}
