using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Classic builds have no marker. Merely naming a directory "app" must not change ownership.
internal static class FusionPortableLayout
{
    private sealed record Descriptor(string Schema);
    private static readonly HashSet<string> Cultures = new(
        "cs de es fr it ja ko pl pt-BR ru tr zh-Hans zh-Hant".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SatelliteNames = new(
        ("Microsoft.VisualBasic.Forms PresentationCore PresentationFramework PresentationUI ReachFramework " +
        "System.Windows.Controls.Ribbon System.Windows.Forms.Design System.Windows.Forms.Primitives System.Windows.Forms " +
        "System.Windows.Input.Manipulations System.Xaml UIAutomationClient UIAutomationClientSideProviders " +
        "UIAutomationProvider UIAutomationTypes WindowsBase WindowsFormsIntegration").Split(' ')
        .Select(x => x + ".resources"), StringComparer.OrdinalIgnoreCase);
    internal static bool Enabled { get; private set; }
    internal static string Home => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    internal static string DefaultData => Path.Combine(Home, "data");

    // Descriptors live in app/. The sibling data tree moves together with
    // Fusion.exe, whereas a separately selected directory stays external.
    internal static bool IsApp(string app) => Enabled&&PortableDataStorage.Same(app,AppContext.BaseDirectory);
    internal static bool IsPortableData(string path,string app)
    {
        if(!IsApp(app))return false;
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return PortableDataStorage.Same(full,DefaultData)||
            full.StartsWith(DefaultData+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }

    internal const string Incompatible="这份资料需要新版目录，请使用对应的 Fusion.exe 打开。";
    internal static bool IncompatibleData(string root) => !Enabled&&
        File.Exists(Path.Combine(root,"library","game-folders.json"));

    internal static void Initialize()
    {
        if (Enabled) return;
        var path = Path.Combine(AppContext.BaseDirectory, "portable-layout.json");
        if (!File.Exists(path))
        {
            if (string.Equals(Path.GetFileName(Environment.ProcessPath), "Fusion.exe", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Fusion 程序目录不完整，请重新完整解压。");
            return;
        }
        AppDataPaths.RejectReparsePoints(path);
        if (new FileInfo(path).Length > 1024 ||
            JsonSerializer.Deserialize<Descriptor>(File.ReadAllBytes(path))?.Schema != "Fusion.Portable/2")
            throw new IOException("Fusion 目录说明无法读取，未切换数据目录。");
        Enabled = true;
        AssemblyLoadContext.Default.Resolving += ResolveSatellite;
    }

    // Framework satellite assemblies are grouped in app/languages. Application language
    // tables are embedded in GameTranslator.dll and retain their usual fallback chain.
    private static Assembly? ResolveSatellite(AssemblyLoadContext context, AssemblyName request)
    {
        if (request.Name is not { } name || !SatelliteNames.Contains(name) ||
            request.CultureName is not { } culture || !Cultures.Contains(culture)) return null;
        var path = Path.Combine(AppContext.BaseDirectory, "languages", culture, name + ".dll");
        if (!File.Exists(path)) return null;
        AppDataPaths.RejectReparsePoints(path);
        var actual = AssemblyName.GetAssemblyName(path);
        if (!string.Equals(actual.Name, name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actual.CultureName, culture, StringComparison.OrdinalIgnoreCase) ||
            request.Version != null && actual.Version != request.Version ||
            actual.GetPublicKeyToken() is not { Length: 8 } token ||
            request.GetPublicKeyToken() is not { Length: 8 } requested || !requested.SequenceEqual(token)) return null;
        return context.LoadFromAssemblyPath(path);
    }
}
