using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A stock UE4 cooked font face is a raw OpenType file. A patch Pak lets the
// renderer load the selected face itself without changing a localization entry.
internal sealed class UnrealLegacyFontPack : IDisposable
{
    private const string FileName = "FusionRuntimeFont_1_P.pak";
    private readonly string dir, pak, record;
    private FileStream? lease;
    private readonly bool createdDirectory;
    private sealed record Owner(string Runtime, string Hash);

    internal static bool Supports(UnrealEngine? engine) => engine is { Major:4, Minor:23 };
    internal static bool AllowedAsset(string path)
    {
        string[] faces = ["Bold", "BoldItalic", "Italic", "Light", "Regular"];
        string[] slate = ["Black", "BlackItalic", "Bold", "BoldCondensed", "BoldCondensedItalic", "BoldItalic", "Italic", "Light", "Regular"];
        return faces.Any(s => path == "Engine/Content/EngineFonts/Faces/Roboto" + s + ".ufont")
            || slate.Any(s => path == "Engine/Content/Slate/Fonts/Roboto-" + s + ".ttf");
    }

    private UnrealLegacyFontPack(UnrealEngine engine)
    {
        dir = Path.Combine(engine.Paks, "FusionRuntimeFonts");
        pak = Path.Combine(dir, FileName);
        record = Path.Combine(dir, "owner.json");
        AppDataPaths.RejectReparsePoints(dir);
        createdDirectory = !Directory.Exists(dir);
        Directory.CreateDirectory(dir);
        string lockPath = Path.Combine(dir, "session.lock");
        AppDataPaths.RejectReparsePoints(lockPath);
        // Only the handle that created the lock may remove it. In particular,
        // opening an existing lock must never claim ownership of its contents.
        try
        {
            lease = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        }
        catch (IOException) when (File.Exists(lockPath))
        {
            AppDataPaths.RejectReparsePoints(lockPath);
            lease = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    internal static UnrealLegacyFontPack? Prepare(string exe, UnrealEngine engine)
    {
        if (!Supports(engine)) return null;
        var preference = GameFontSettings.Read(exe);
        UnrealGameAdapter.Stopped(exe);
        // A connected game may enable translation later. UE mounts Pak fonts
        // before its first window, so both connected launch modes prepare them.
        string catalog = UnrealGameAdapter.PrepareCatalog(exe, engine, fontFacesOnly:true);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(catalog));
        string[] faces = doc.RootElement.TryGetProperty("stockFontFaces", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().Take(32).Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()!).Where(AllowedAsset).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() : [];
        if (faces.Length == 0)
        {
            Recover(engine);
            if (preference.Custom) throw new IOException("此资源包没有可替换的标准 Unreal 字体。请选择默认字体后启动。");
            return null;
        }
        string fallback = Path.Combine(AppContext.BaseDirectory, "adapters", "gamemaker", "bridge-font.otf");
        string source = preference.Custom ? preference.Path : fallback;
        AppDataPaths.RejectReparsePoints(source);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 12 or > 32 * 1024 * 1024) throw new IOException("字体文件大小超出范围。");
        var bytes = new byte[checked((int)input.Length)]; input.ReadExactly(bytes);
        if (!bytes.AsSpan(0,4).SequenceEqual("OTTO"u8) && !bytes.AsSpan(0,4).SequenceEqual(new byte[]{0,1,0,0}))
            throw new IOException("此游戏需要独立的 TTF 或 OTF 字体文件。");
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (preference.Custom && !hash.Equals(preference.Hash,StringComparison.OrdinalIgnoreCase))
            throw new IOException("已保存的字体文件发生变化，请重新选择。");
        var owner = new UnrealLegacyFontPack(engine);
        string stage = Path.Combine(owner.dir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            owner.ReleaseOwned(engine.Runtime);
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Write(file, faces, bytes);
            string digest = Digest(stage);
            PortableDataStorage.WriteJson(owner.record, new Owner(engine.Runtime, digest));
            File.Move(stage, owner.pak);
            return owner;
        }
        catch { owner.Dispose(); throw; }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    internal static void Recover(UnrealEngine engine)
    {
        string dir = Path.Combine(engine.Paks, "FusionRuntimeFonts");
        if (!Supports(engine) || !Directory.Exists(dir)) return;
        UnrealGameAdapter.Stopped(engine.Runtime);
        using var holder = new UnrealLegacyFontPack(engine);
        holder.ReleaseOwned(engine.Runtime);
    }

    private static string Digest(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private void ReleaseOwned(string runtime)
    {
        AppDataPaths.RejectReparsePoints(pak); AppDataPaths.RejectReparsePoints(record);
        if (!File.Exists(record))
        {
            if (File.Exists(pak)) throw new IOException("字体包同名文件缺少 Fusion 所有权记录，已保留。");
            return;
        }
        if (new FileInfo(record).Length > 4096) throw new IOException("字体包记录无效。");
        var owner = JsonSerializer.Deserialize<Owner>(File.ReadAllBytes(record));
        if (owner is null || !string.Equals(owner.Runtime,runtime,StringComparison.OrdinalIgnoreCase) ||
            (File.Exists(pak) && !string.Equals(owner.Hash,Digest(pak),StringComparison.OrdinalIgnoreCase)))
            throw new IOException("字体包或记录已被修改，已保留原文件。");
        if (File.Exists(pak)) File.Delete(pak);
        File.Delete(record);
    }

    internal static void Write(Stream file, IReadOnlyList<string> faces, byte[] bytes)
    {
        using var writer = new BinaryWriter(file, Encoding.UTF8, true);
        byte[] digest = SHA1.HashData(bytes);
        void Entry(BinaryWriter target)
        {
            target.Write(0L); target.Write((long)bytes.Length); target.Write((long)bytes.Length);
            target.Write(0); target.Write(digest); target.Write((byte)0); target.Write(0);
        }
        static void FString(BinaryWriter target, string s)
        {
            byte[] value = Encoding.ASCII.GetBytes(s);
            target.Write(value.Length + 1); target.Write(value); target.Write((byte)0);
        }
        Entry(writer); writer.Write(bytes);
        long offset = file.Position;
        using var buffer = new MemoryStream();
        using (var index = new BinaryWriter(buffer, Encoding.UTF8, true))
        {
            FString(index, "../../../"); index.Write(faces.Count);
            foreach (string path in faces) { FString(index, path); Entry(index); }
        }
        byte[] table = buffer.ToArray(); writer.Write(table);
        writer.Write(0x5a6f12e1u); writer.Write(3); writer.Write(offset); writer.Write((long)table.Length);
        writer.Write(SHA1.HashData(table));
    }

    internal void Finish(UnrealEngine engine)
    {
        try { ReleaseOwned(engine.Runtime); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { AppLog.Write("unreal-font","字体包将在游戏退出后或下次启动时重新核验。",e); }
        finally { Dispose(); }
    }
    public void Dispose()
    {
        var held = Interlocked.Exchange(ref lease, null);
        if (held is null) return;
        held.Dispose();
        if (!createdDirectory) return;
        try
        {
            AppDataPaths.RejectReparsePoints(dir);
            Directory.Delete(dir, recursive: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        { /* Another session or a retained font package can still own this directory. */ }
    }
}
