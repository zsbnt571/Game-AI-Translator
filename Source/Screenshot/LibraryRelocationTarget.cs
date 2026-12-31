namespace ScreenshotTranslationUiTester;

// A display name and an engine are hints. Neither is an identity. Keep the
// selected binary's snapshot until the final library transaction.
internal sealed record LibraryRelocationTarget(string Exe,long Bytes,DateTime Created,DateTime Modified)
{
    private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    private static string Parent(string path)=>Path.GetFileName(Path.GetDirectoryName(path))??"";
    internal static LibraryRelocationTarget Capture(string path)
    {
        path=Path.GetFullPath(path);
        AppDataPaths.RejectReparsePoints(path);
        var file=new FileInfo(path);
        if(!file.Exists||!Same.Equals(file.Extension,".exe")||LibraryImport.IsMacMetadata(path))
            throw new IOException(UiLanguage.Text("找不到所选程序。"));
        return new(path,file.Length,file.CreationTimeUtc,file.LastWriteTimeUtc);
    }
    internal void Verify()
    {
        if(this!=Capture(Exe))throw new IOException(UiLanguage.Text("程序或记录已变化，请重新查找。"));
    }
    internal int Rank(string before)
    {
        if(!Same.Equals(Path.GetFileName(before),Path.GetFileName(Exe)))return 2;
        string from=Parent(before),to=Parent(Exe);
        string left=VersionMaterials.VersionStem(before)??from,right=VersionMaterials.VersionStem(Exe)??to;
        if(!Same.Equals(left,right)||!TranslationVersionSuggestions.Specific(left)||
            left.ToLowerInvariant() is "bin" or "build" or "release" or "windows" or "win64" or "win32" or "x64" or "x86" or "games" or "program files")
            return 2;
        return Same.Equals(from,to)?0:1;
    }
    internal bool NeedsConfirmation(string before,string expected,string detected)=>
        Rank(before)>0||EngineStructureDetection.NeedsRefresh(expected)||!Same.Equals(expected,detected);
    public override string ToString()=>Parent(Exe)+"    ·    "+Exe;
}
