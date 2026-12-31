using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace ScreenshotTranslationUiTester;

internal static partial class UnityEmbeddedAdapter
{
    // The bundled Mono loader has assembly-level compiler attributes. Some
    // stripped players abort inside Mono before the preloader can log an
    // error. Inspect type definitions only, never load or replace a game's
    // managed assemblies. Existing third-party loaders have their own profile.
    internal static bool MissingMonoCompilerAttribute(MetadataReader reader)
    {
        if(!reader.IsAssembly)return false;
        var assembly=reader.GetAssemblyDefinition();
        if(!reader.StringComparer.Equals(assembly.Name,"mscorlib")||assembly.Version.Major!=4)return false;
        bool core=false;
        foreach(var id in reader.TypeDefinitions)
        {
            var type=reader.GetTypeDefinition(id);
            if(reader.StringComparer.Equals(type.Name,"CompilationRelaxationsAttribute")&&
                reader.StringComparer.Equals(type.Namespace,"System.Runtime.CompilerServices"))return false;
            if(reader.StringComparer.Equals(type.Name,"Object")&&reader.StringComparer.Equals(type.Namespace,"System"))core=true;
        }
        if(!core)return false;
        foreach(var id in reader.ExportedTypes)
        {
            var type=reader.GetExportedType(id);
            if(reader.StringComparer.Equals(type.Name,"CompilationRelaxationsAttribute")&&
                reader.StringComparer.Equals(type.Namespace,"System.Runtime.CompilerServices"))return false;
        }
        return true;
    }

    internal static void CheckBundledMonoProfile(UnityEmbeddedGame game)
    {
        if(game.Backend!="Mono")return;
        string path=SafePath(game.DataRoot,"Managed/mscorlib.dll");
        if(!File.Exists(path))return;
        try
        {
            using var stream=File.OpenRead(path);
            if(stream.Length is <512 or >32*1024*1024)return;
            using var pe=new PEReader(stream,PEStreamOptions.PrefetchMetadata);
            if(!pe.HasMetadata||!MissingMonoCompilerAttribute(pe.GetMetadataReader()))return;
        }
        catch(BadImageFormatException){return;}
        throw new EmbeddedCompatibilityException(UiLanguage.Text("游戏的 Mono 运行库缺少内嵌翻译所需的组件，已阻止可能导致闪退的启动。请使用普通启动或屏幕翻译。"));
    }
}
