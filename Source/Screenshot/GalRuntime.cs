using System.IO.Compression;
using System.Security.Cryptography;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
namespace ScreenshotTranslationUiTester;

// Optional, separately obtained portable release. Never search the game
// directory, PATH, user profile or a user's existing translator installation.
internal static class GalRuntime
{
    internal const string Artemis="gal-artemis-runtime", Kiri="gal-kiri-runtime";
    internal const string Archive="LunaTranslator_x64.zip";
    internal const string Notice="实验性实时接入。能否显示译文取决于游戏运行时的文字来源。";
    internal const string ComponentNotice="要尝试内嵌翻译，请将官方原包 LunaTranslator_x64.zip（v12.1.4.12）放入 app/tools/gal/，无需解压。是否能回填取决于游戏的文字来源。";
    internal const string Digest="3141FD435E6418B040FEF09297A170EB9814722550A3BBDACC2927D7A97E83CE";
    private static readonly string Package=Path.Combine(AppContext.BaseDirectory,"tools","gal",Archive);
    private static readonly object Gate=new();
    private static (long size,long modified,long created,bool valid)? cached;
    internal static bool Handles(string? id)=>id is Artemis or Kiri;
    internal static FileStream Verify()
    {
        var stream=File.Open(Package,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(stream.Length!=66977043||Convert.ToHexString(SHA256.HashData(stream))!=Digest)throw new InvalidDataException("LunaTranslator v12.1.4.12");
            stream.Position=0;
            return stream;
        }
        catch{stream.Dispose();throw;}
    }
    internal static bool Available()
    {
        try
        {
            var file=new FileInfo(Package);
            lock(Gate)
            {
                if(!file.Exists||file.Length!=66977043){cached=null;return false;}
                var modified=file.LastWriteTimeUtc.Ticks;
                var created=file.CreationTimeUtc.Ticks;
                if(cached is {} v&&v.size==file.Length&&v.modified==modified&&v.created==created)return v.valid;
                // A copy may hold an exclusive handle just after writing its
                // final byte. A sharing violation is not a bad digest.
                bool valid;
                try{using var check=Verify();valid=true;}
                catch(InvalidDataException){valid=false;}
                cached=(file.Length,modified,created,valid);
                return valid;
            }
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException){return false;}
    }

    // Classifying the game and reading a script do not imply that an
    // external provider can draw into a running engine. Source-script
    // adapters are selected separately and have no pointer-size dependency.
    internal static bool RuntimeLayout(ArtemisScenario.Layout layout,Machine machine)=>
        machine==Machine.I386&&layout.Format=="pf8"&&layout.Ast>0&&layout.Has("system/first.iet")&&
        layout.Has("system/msg/message.lua")&&!layout.Has("system/macro.iet");
    internal static string? Family(GameInfo game)
    {
        var dir=Path.GetDirectoryName(game.ExePath)!;
        if(game.Engine!="Artemis"&&!KiriScenario.Supports(game.Engine))return null;
        Machine machine;
        using(var file=File.OpenRead(game.ExePath))
        using(var pe=new PEReader(file))
        {
            machine=pe.PEHeaders.CoffHeader.Machine;
            if(pe.PEHeaders.IsDll||machine is not (Machine.I386 or Machine.Amd64))return null;
        }
        if(game.Engine=="Artemis")
        {
            if(ArtemisScenario.HasLive(game)||ScenarioFilePatch.HasRecord(game))return null;
            var layout=ArtemisScenario.Volumes(dir);
            return RuntimeLayout(layout,machine)?Artemis:null;
        }
        return machine==Machine.I386&&KiriScenario.Signed(dir)&&KiriScenario.Detect(dir,game.ExePath)&&
            !KiriLivePatch.HasRecord(game)&&!KiriScenario.HasRecord(game)?Kiri:null;
    }
    internal static GameInfo Offer(GameInfo game)
    {
        try
        {
            if(game.AdapterId==null&&Family(game) is {} id)
                return Available()
                    ? game with{AdapterId=id,Support=SupportLevel.Candidate,Details=Notice,NeedsGalComponent=false}
                    : game with{NeedsGalComponent=true};
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException){}
        return game;
    }
    // Match the cached capability to the package outside the game folder.
    // On capture use the observation that created this GameInfo, not another
    // disk read that could already refer to the next package.
    internal static string PackageStamp(GameInfo game,bool capture=false)
    {
        bool offered=Handles(game.AdapterId);
        if(!offered&&!game.NeedsGalComponent)return "";
        return (capture?offered:Available())?"|gal:ready":"|gal:absent";
    }
    internal static void Check(GameInfo game)
    {
        if(!Handles(game.AdapterId)||!Available()||Family(game)!=game.AdapterId)
            throw new IOException("游戏或翻译组件已改变，请重新检测。");
    }
}
