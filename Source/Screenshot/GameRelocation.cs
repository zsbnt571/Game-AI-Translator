namespace ScreenshotTranslationUiTester;

internal static class GameRelocation
{
    // TranslationOrigin may also point to a *live* copy sharing text only.
    internal static string[] History(RecentGame g) =>
        new[]{g.ExePath}.Concat(g.FormerPaths??Legacy(g.TranslationOrigin))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string[] Legacy(string? origin) =>
        origin!=null && Path.IsPathFullyQualified(origin) && origin.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
        && !File.Exists(origin) ? [origin] : [];

    internal static string[] Former(string exe)
    {
        if(string.IsNullOrWhiteSpace(exe))return [];
        return TranslationGameLocation.Former(exe)??Legacy(TranslationGameLocation.Origin(exe));
    }

    // Prefer settings the player has already changed at the new location.
    internal static string For(string exe,Func<string,string> file)
    {
        foreach(string p in new[]{exe}.Concat(Former(exe)))
        {
            string f=file(p);
            if(File.Exists(f)||Directory.Exists(f))return f;
        }
        return file(exe);
    }

    // Only inspect receipts in the same adapter family. Never follow a
    // game path sourced from a receipt or trust a basename as identity.
    internal static IEnumerable<(string File,T Value)> Receipts<T>(string record,Func<T,string> owner) where T:class
    {
        string relative=Path.GetRelativePath(AppDataPaths.Root,record);
        var parts=relative.Split(Path.DirectorySeparatorChar);
        if(parts.Length<3||parts[0]==".."||Path.IsPathRooted(relative)||parts[1].Length!=64)yield break;
        string root=Path.Combine(AppDataPaths.Root,parts[0]);
        if(!Directory.Exists(root))yield break;
        AppDataPaths.RejectReparsePoints(root);
        foreach(var dir in Directory.EnumerateDirectories(root))
        {
            if(Path.GetFileName(dir).Length!=64)continue;
            var file=Path.Combine(dir,Path.Combine(parts.Skip(2).ToArray()));
            if(file.Equals(record,StringComparison.OrdinalIgnoreCase)||!File.Exists(file))continue;
            AppDataPaths.RejectReparsePoints(file);
            if(new FileInfo(file).Length>65536)continue;
            T? item;
            try{item=System.Text.Json.JsonSerializer.Deserialize<T>(File.ReadAllBytes(file));}
            catch(System.Text.Json.JsonException){continue;}
            if(item==null||string.IsNullOrEmpty(owner(item))||!Path.IsPathFullyQualified(owner(item))||
                !GameComponentSafety.Key(owner(item)).Equals(Path.GetFileName(dir),StringComparison.OrdinalIgnoreCase))continue;
            yield return (file,item);
        }
    }
    internal static void Backup(string path)
    {
        if(!File.Exists(path))return;
        var dir=Path.Combine(AppDataPaths.Root,"relocation-backups");
        Directory.CreateDirectory(dir);
        var file=Path.Combine(dir,Path.GetFileName(path)+"."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))+".bak");
        AppDataPaths.RejectReparsePoints(file);
        if(!File.Exists(file))File.Copy(path,file);
        using var saved=File.OpenRead(file);
        using var current=File.OpenRead(path);
        if(!System.Security.Cryptography.SHA256.HashData(saved).SequenceEqual(System.Security.Cryptography.SHA256.HashData(current)))
            throw new IOException(UiLanguage.Text("组件备份失败，未安装。"));
    }
}
