using System.Buffers.Binary;
using System.Text;

namespace ScreenshotTranslationUiTester;

// VBIN field types and table IDs follow VIS517Ext (Deniz Oezmen), BSD-3-Clause.
// See VisionaireCatalogNotice.txt. This builder never writes an archive or runs Lua.
internal static class VisionaireRuntimeDocument184
{
    internal const string ScriptName = "__FusionVisionaire184_Runtime";
    internal const string FontNamePrefix = "__FusionVisionaire184_Font_";
    private const int MaxBytes = 128 * 1024 * 1024;
    private const int MaxStringBytes = 8 * 1024 * 1024;
    private const int MaxScriptBytes = 1024 * 1024;
    private const int MaxRows = 200_000;
    private const int MaxFonts = 2048;
    private const int MaxScripts = 4096;
    private const int MaxWork = 3_000_000;
    private const int TableMarker = 101010101, VersionedTableMarker = 101010102;
    // Format TableIdMapping entries for Fonts (103) and Scripts (649), not game IDs.
    private const int FontTableId = 3, ScriptTableId = 30;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal sealed record FontClone(int SourceId, int CloneId, string CloneName);
    internal sealed record Preflight(int Version, int Revision, int FontCount, int ScriptCount,
        bool ExistingHookRisk, bool ContainsRuntimeMarkers);
    internal sealed record Result(byte[] Document, IReadOnlyList<FontClone> FontMap, Preflight Inspection);

    internal static Dictionary<int,string> TrueTypeFaces(byte[] mainData)
    {
        var parsed=new Parser(mainData,CancellationToken.None).Parse();
        return parsed.Fonts.Rows.Where(f=>f.Fields["FontTrueTypeFont"].Value is true&&
            f.Fields["FontTrueTypeFontPath"].Value is string {Length:>0 and <=1024})
            .ToDictionary(f=>f.Id,f=>(string)f.Fields["FontTrueTypeFontPath"].Value!);
    }

    internal static Preflight Inspect(byte[] mainData, CancellationToken token = default) =>
        new Parser(mainData, token).Parse().Inspection;

    // mainData is the complete decoded structure and values, without the 16-byte VBIN header.
    // tableEntries is the decoded original header counter, NOT the encrypted VXX seed.
    // Existing scripts are preserved. The caller decides whether ExistingHookRisk is acceptable.
    internal static Result Build(byte[] mainData, uint tableEntries, string bootstrap, string fontPath,
        CancellationToken token = default, string? packagedFont = null)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(bootstrap);
        if (string.IsNullOrWhiteSpace(bootstrap) || bootstrap.Contains('\0') ||
            bootstrap.Length > MaxScriptBytes || Utf8.GetByteCount(bootstrap) > MaxScriptBytes)
            throw Bad("启动脚本为空、含空字符或超过 1 MiB 上限。");
        string normalizedFont = ValidateFontPath(fontPath, token, packagedFont);
        var parsed = new Parser(mainData, token).Parse();
        if (parsed.Inspection.ContainsRuntimeMarkers)
            throw Bad("主数据已含 Fusion 运行脚本或字体标记，未重复追加。");
        int fontCount = parsed.Fonts.Rows.Count;
        if (fontCount == 0 || fontCount > MaxFonts / 2 || parsed.Scripts.Rows.Count >= MaxScripts)
            throw Bad("字体或脚本数量超过追加上限。");
        if (tableEntries == 0 || tableEntries > MaxWork || tableEntries + 1L + fontCount > MaxWork)
            throw Bad("原 VBIN 对象计数无效或超过上限。");

        int scriptId = NextId(parsed.Scripts.Rows);
        int nextFont = NextId(parsed.Fonts.Rows);
        if ((long)nextFont + fontCount - 1 > int.MaxValue) throw Bad("字体编号空间已用尽。");
        var fontMap = new List<FontClone>(fontCount);
        var cloneRows = new List<byte[]>(fontCount);
        byte[] pathValue = EncodeString(normalizedFont);
        int cloneIndex = 0;
        foreach (var row in parsed.Fonts.Rows)
        {
            token.ThrowIfCancellationRequested();
            int id = checked(nextFont + cloneIndex++);
            string name = FontNamePrefix + row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            fontMap.Add(new(row.Id, id, name));
            var edits = new List<Edit>
            {
                FieldEdit(row, "id", EncodeInt(id)),
                FieldEdit(row, "name", EncodeString(name)),
                FieldEdit(row, "FontTrueTypeFont", [1]),
                FieldEdit(row, "FontTrueTypeFontPath", pathValue)
            };
            cloneRows.Add(Apply(mainData, row.Start, row.End, edits, token));
        }
        byte[] scriptRow = EncodeScript(parsed.Scripts.Template!, scriptId, bootstrap);
        var patches = new List<Edit>();
        AppendTable(patches, parsed.Scripts, [scriptRow]);
        AppendTable(patches, parsed.Fonts, cloneRows);
        AppendLinks(patches, parsed.ScriptLinks, [scriptId], ScriptTableId);
        AppendLinks(patches, parsed.FontLinks, fontMap.Select(f => f.CloneId), FontTableId);
        byte[] body = Apply(mainData, 0, mainData.Length, patches, token);
        if (body.Length > MaxBytes - 16) throw Bad("生成的 VBIN 超过 128 MiB 上限。");
        byte[] document = new byte[body.Length + 16];
        "VBIN"u8.CopyTo(document);
        BinaryPrimitives.WriteUInt32LittleEndian(document.AsSpan(4), checked(tableEntries + 1u + (uint)fontCount));
        BinaryPrimitives.WriteUInt32LittleEndian(document.AsSpan(8), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(document.AsSpan(12), (uint)body.Length);
        body.CopyTo(document, 16);
        token.ThrowIfCancellationRequested();
        return new(document, fontMap.AsReadOnly(), parsed.Inspection);
    }

    private static InvalidDataException Bad(string message) => new(message);
    private static int NextId(List<Row> rows)
    {
        int max = rows.Count == 0 ? -1 : rows.Max(r => r.Id);
        if (max == int.MaxValue) throw Bad("对象编号空间已用尽。");
        return max + 1;
    }
    private static string ValidateFontPath(string path, CancellationToken token, string? packagedFont = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length is < 4 or > 1024 || path.Any(char.IsControl) ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
            path.AsSpan(2).Contains(':') || path.IndexOfAny(['"', '<', '>', '|', '?', '*']) >= 0)
            throw Bad("字体必须是本机绝对文件路径，不能是网络、设备或数据流路径。");
        foreach (string part in path[3..].Split(['\\', '/']))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.'))
                throw Bad("字体路径包含空片段或非规范路径。");
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "123456789¹²³".Contains(stem[3])))
                throw Bad("字体路径包含设备名称。");
        }
        string full = Path.GetFullPath(path);
        string extension = Path.GetExtension(full);
        if (!extension.Equals(".otf", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase))
            throw Bad("字体路径必须指向 OTF 或 TTF 文件。");
        // The upgrade transaction publishes the font and document together. On a
        // clean install only the destination leaf may be absent. Check its parents
        // and the bundled bytes, but encode the final destination in the document.
        bool pendingCopy = false;
        for (string? at = full; at is not null; at = Path.GetDirectoryName(at))
        {
            token.ThrowIfCancellationRequested();
            FileAttributes attributes;
            try { attributes = File.GetAttributes(at); }
            catch (FileNotFoundException) when (at == full && packagedFont is not null)
            {
                pendingCopy = true;
                continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw Bad("字体路径含链接，未跟随到其他位置。");
        }
        if (pendingCopy)
        {
            ValidateFontPath(packagedFont!, token);
            return full.Replace('\\', '/');
        }
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 12 or > 64 * 1024 * 1024) throw Bad("字体文件大小无效。");
        Span<byte> signature = stackalloc byte[4];
        stream.ReadExactly(signature);
        if (!signature.SequenceEqual("OTTO"u8) && !signature.SequenceEqual(new byte[] { 0, 1, 0, 0 }))
            throw Bad("字体文件头不是受支持的 OpenType/TrueType 字体。");
        return full.Replace('\\', '/');
    }

    private sealed record Node(int Id, string Name, string Type, Node[] Children);
    private sealed record SpanField(int Start, int End, object? Value);
    private sealed class Row(int start)
    {
        internal int Start = start, End, Id;
        internal string Name = "";
        internal Dictionary<string, SpanField> Fields = new(StringComparer.Ordinal);
    }
    private sealed class Section(int countOffset, int count, Node? template)
    {
        internal int CountOffset = countOffset, Count = count, End;
        internal Node? Template = template;
        internal List<Row> Rows = [];
        internal List<int> LinkIds = [];
    }
    private sealed record Parsed(Section Scripts, Section Fonts, Section ScriptLinks, Section FontLinks, Preflight Inspection);
    private sealed record Edit(int Start, int End, byte[] Bytes);

    private static Edit FieldEdit(Row row, string name, byte[] value)
    {
        var span = row.Fields[name];
        return new(span.Start, span.End, value);
    }
    private static byte[] EncodeInt(int value)
    {
        var bytes = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(bytes, value); return bytes;
    }
    private static byte[] EncodeString(string value)
    {
        int length = Utf8.GetByteCount(value);
        if (length >= MaxStringBytes) throw Bad("新增字符串超过上限。");
        var bytes = new byte[length + 5];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, length + 1);
        Utf8.GetBytes(value.AsSpan(), bytes.AsSpan(4, length));
        return bytes;
    }
    private static byte[] EncodeScript(Node template, int id, string bootstrap)
    {
        var fields = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["id"] = EncodeInt(id), ["name"] = EncodeString(ScriptName),
            ["order"] = EncodeInt(0), ["lastModified"] = EncodeInt(-1),
            ["ScriptScript"] = EncodeString(bootstrap), ["ScriptType"] = EncodeInt(1)
        };
        using var output = new MemoryStream();
        foreach (var field in template.Children) output.Write(fields[field.Name]);
        return output.ToArray();
    }
    private static void AppendTable(List<Edit> patches, Section section, IReadOnlyList<byte[]> rows)
    {
        patches.Add(new(section.CountOffset, section.CountOffset + 4, EncodeInt(checked(section.Count + rows.Count))));
        long length = rows.Sum(r => (long)r.Length);
        if (length > MaxBytes) throw Bad("追加对象超过字节上限。");
        var output = new byte[(int)length]; int at = 0;
        foreach (var row in rows) { row.CopyTo(output, at); at += row.Length; }
        patches.Add(new(section.End, section.End, output));
    }
    private static void AppendLinks(List<Edit> patches, Section section, IEnumerable<int> ids, int tableId)
    {
        int[] values = ids.ToArray();
        if ((long)section.Count + values.Length > MaxRows) throw Bad("追加链接超过数量上限。");
        byte[] links = new byte[values.Length * 10];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(links.AsSpan(i * 10), values[i]);
            BinaryPrimitives.WriteInt32LittleEndian(links.AsSpan(i * 10 + 4), tableId);
            links[i * 10 + 9] = 1;
        }
        patches.Add(new(section.CountOffset, section.CountOffset + 4, EncodeInt(section.Count + values.Length)));
        patches.Add(new(section.End, section.End, links));
    }
    private static byte[] Apply(byte[] data, int start, int end, IEnumerable<Edit> edits, CancellationToken token)
    {
        Edit[] ordered = edits.OrderBy(e => e.Start).ThenBy(e => e.End).ToArray();
        long length = end - start;
        foreach (var edit in ordered) length += edit.Bytes.Length - (long)(edit.End - edit.Start);
        if (length < 0 || length > MaxBytes) throw Bad("构建结果超过字节上限。");
        var output = new byte[(int)length];
        int cursor = start, at = 0;
        foreach (var edit in ordered)
        {
            token.ThrowIfCancellationRequested();
            if (edit.Start < cursor || edit.End < edit.Start || edit.End > end)
                throw Bad("修改范围重叠或越界。");
            int preserved = edit.Start - cursor;
            data.AsSpan(cursor, preserved).CopyTo(output.AsSpan(at)); at += preserved;
            edit.Bytes.CopyTo(output, at); at += edit.Bytes.Length;
            cursor = edit.End;
        }
        data.AsSpan(cursor, end - cursor).CopyTo(output.AsSpan(at));
        return output;
    }

    private sealed class Parser
    {
        private readonly byte[] data;
        private readonly CancellationToken token;
        private int pos, work, schemaNodes, version, revision;
        private bool versioned;
        private Section? scripts, fonts, scriptLinks, fontLinks;
        internal Parser(byte[] value, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length is < 4 or > MaxBytes) throw Bad("解码主数据大小无效。");
            data = value; token = cancellation;
        }
        private void Tick(int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 96 || ++work > MaxWork) throw Bad("主数据结构超过深度或工作量上限。");
        }
        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > data.Length - pos) throw Bad("主数据被截断。");
            var result = data.AsSpan(pos, count); pos += count; return result;
        }
        private int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        private int Count()
        {
            int count = Int();
            if (count < 0 || count > MaxRows) throw Bad("对象或向量数量无效。");
            return count;
        }
        private string? String(bool keep)
        {
            int length = Int();
            if (length < 0 || length > MaxStringBytes) throw Bad("字符串长度无效。");
            var bytes = Take(length);
            if (bytes.Length > 0 && bytes[^1] == 0) bytes = bytes[..^1];
            if (bytes.Contains((byte)0)) throw Bad("字符串含内嵌空字符。");
            if (keep) return Utf8.GetString(bytes);
            Utf8.GetCharCount(bytes); return null;
        }
        private Node Schema(int depth = 0)
        {
            Tick(depth);
            if (++schemaNodes > 30_000) throw Bad("字段模板数量超过上限。");
            int id = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            int count = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            (string name, string type) = VisionaireCatalog183.RuntimeField184(id);
            if (count > 4096) throw Bad("字段模板子项超过上限。");
            var children = new Node[count]; var ids = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                children[i] = Schema(depth + 1);
                if (!ids.Add(children[i].Id)) throw Bad("字段模板含重复子项。");
            }
            if (type != "Table" && type != "Links" && count != 0) throw Bad("标量字段带有不支持的子模板。");
            return new(id, name, type, children);
        }
        private static Node Required(Node parent, string name, string type)
        {
            var matches = parent.Children.Where(n => n.Name == name).ToArray();
            if (matches.Length != 1 || matches[0].Type != type) throw Bad("缺少唯一受支持字段：" + name);
            return matches[0];
        }
        private static Node TableTemplate(Node root, string name, string rowName)
        {
            Node table = Required(root, name, "Links");
            if (table.Children.Length != 1 || table.Children[0].Name != rowName || table.Children[0].Type != "Table")
                throw Bad("对象表模板不受支持：" + name);
            return table.Children[0];
        }
        internal Parsed Parse()
        {
            Node root = Schema();
            if (root.Name != "VisionaireAdventure" || root.Type != "Table") throw Bad("主模板不是 Visionaire 项目。");
            Node script = TableTemplate(root, "Scripts", "Script");
            var scriptFields = new Dictionary<string, string>(StringComparer.Ordinal)
            { ["name"] = "String", ["id"] = "Int", ["order"] = "Int", ["lastModified"] = "Int", ["ScriptScript"] = "String", ["ScriptType"] = "Int" };
            if (script.Children.Length != scriptFields.Count || script.Children.Any(f =>
                !scriptFields.TryGetValue(f.Name, out string? t) || f.Type != t)) throw Bad("脚本模板不受支持。");
            Node font = TableTemplate(root, "Fonts", "Font");
            Required(font, "id", "Int"); Required(font, "name", "String");
            Required(font, "FontTrueTypeFont", "Bool"); Required(font, "FontTrueTypeFontPath", "Path");
            Node game = Required(root, "Game", "Table");
            if (Required(game, "GameScriptLinks", "Links").Children.Length != 0 ||
                Required(game, "GameFontLinks", "Links").Children.Length != 0)
                throw Bad("游戏脚本或字体链接模板不受支持。");
            Required(root, "version", "Int"); Required(root, "revision", "Int");
            Value(root, null, null, 0);
            if (pos != data.Length || scripts is null || fonts is null || scriptLinks is null || fontLinks is null)
                throw Bad("主数据存在未解析尾部或缺少目标对象表。");
            ValidateRows(scripts); ValidateRows(fonts);
            ValidateLinks(scriptLinks, scripts); ValidateLinks(fontLinks, fonts);
            bool owned = scripts.Rows.Any(r => r.Name == ScriptName) || fonts.Rows.Any(r => r.Name.StartsWith(FontNamePrefix, StringComparison.Ordinal));
            return new(scripts, fonts, scriptLinks, fontLinks,
                new(version, revision, fonts.Count, scripts.Count, scripts.Count > 0, owned));
        }
        private static void ValidateRows(Section section)
        {
            var ids = new HashSet<int>();
            foreach (var row in section.Rows)
                if (row.Id < 0 || !ids.Add(row.Id)) throw Bad("字体或脚本表包含负数或重复对象编号。");
        }
        private static void ValidateLinks(Section links, Section rows)
        {
            var known = rows.Rows.Select(r => r.Id).ToHashSet(); var seen = new HashSet<int>();
            foreach (int id in links.LinkIds)
                if (!known.Contains(id) || !seen.Add(id)) throw Bad("字体或脚本链接悬空或重复。");
        }
        private object? Value(Node node, Node? parent, Row? row, int depth)
        {
            Tick(depth);
            object? result = null;
            bool isRoot = parent is null;
            if (isRoot)
            {
                versioned = Int() == VersionedTableMarker;
                if (!versioned) pos -= 4;
            }
            if (node.Type == "Links")
            {
                bool targetTable = parent?.Name == "VisionaireAdventure" && node.Name is "Scripts" or "Fonts";
                bool targetLinks = parent?.Name == "Game" && node.Name is "GameScriptLinks" or "GameFontLinks";
                int countOffset = pos, count = Int(); Section? section = null;
                if (count is TableMarker or VersionedTableMarker)
                {
                    if (targetLinks) throw Bad("游戏链接被编码为对象表。");
                    if (count == VersionedTableMarker) Int();
                    countOffset = pos; count = Count();
                    if (node.Children.Length != 1 || node.Children[0].Type != "Table") throw Bad("对象表缺少行模板。");
                    if (targetTable)
                    {
                        if (count > (node.Name == "Fonts" ? MaxFonts : MaxScripts)) throw Bad("字体或脚本表超过上限。");
                        section = new(countOffset, count, node.Children[0]);
                        if (node.Name == "Scripts") { if (scripts is not null) throw Bad("脚本表重复。"); scripts = section; }
                        else { if (fonts is not null) throw Bad("字体表重复。"); fonts = section; }
                    }
                    for (int i = 0; i < count; i++)
                    {
                        Row? captured = targetTable ? new(pos) : null;
                        Value(node.Children[0], node, captured, depth + 1);
                        if (captured is not null)
                        {
                            captured.End = pos;
                            captured.Id = (int)captured.Fields["id"].Value!;
                            captured.Name = (string)captured.Fields["name"].Value!;
                            section!.Rows.Add(captured);
                        }
                    }
                }
                else
                {
                    if (targetTable || count < 0 || count > MaxRows || node.Children.Length != 0) throw Bad("链接数量或模板无效。");
                    if (targetLinks)
                    {
                        section = new(countOffset, count, null);
                        if (node.Name == "GameScriptLinks") { if (scriptLinks is not null) throw Bad("游戏脚本链接重复。"); scriptLinks = section; }
                        else { if (fontLinks is not null) throw Bad("游戏字体链接重复。"); fontLinks = section; }
                    }
                    for (int i = 0; i < count; i++)
                    {
                        Tick(depth + 1);
                        var link = Take(10);
                        if (section is not null)
                        {
                            int type = BinaryPrimitives.ReadInt32LittleEndian(link[4..]);
                            int expected = node.Name == "GameFontLinks" ? FontTableId : ScriptTableId;
                            if (type != expected || link[8] != 0 || link[9] != 1) throw Bad("字体或脚本链接类型不受支持。");
                            section.LinkIds.Add(BinaryPrimitives.ReadInt32LittleEndian(link));
                        }
                    }
                }
                if (section is not null) section.End = pos;
            }
            else
            {
                foreach (var child in node.Children)
                {
                    int fieldStart = pos;
                    var value = Value(child, node, null, depth + 1);
                    if (row is not null) row.Fields.Add(child.Name, new(fieldStart, pos, value));
                    if (isRoot && child.Name == "version") version = (int)value!;
                    if (isRoot && child.Name == "revision") revision = (int)value!;
                }
                switch (node.Type)
                {
                    case "Table": break;
                    case "Int": result = Int(); break;
                    case "Float": Take(4); break;
                    case "Bool": byte flag = Take(1)[0]; if (flag > 1) throw Bad("布尔字段无效。"); result = flag != 0; break;
                    case "String": case "Path": result = String(parent?.Name is "Font" or "Script" && node.Name is "name" or "FontTrueTypeFontPath"); break;
                    case "Text": String(false); String(false); Int(); break;
                    case "Point": Take(8); break;
                    case "Rect": Take(16); break;
                    case "Sprite": String(false); Take(4); String(false); Take(16); break;
                    case "Link": Take(10); break;
                    default:
                        if (!node.Type.StartsWith('V')) throw Bad("字段值类型尚不支持。");
                        int id = node.Type[1..] switch
                        { "Int" => 13, "Float" => 34, "Bool" => 21, "String" => 12, "Path" => 7, "Point" => 8, "Rect" => 9, "Sprite" => 29, "Text" => 26, _ => throw Bad("向量类型尚不支持。") };
                        var (name, type) = VisionaireCatalog183.RuntimeField184(id);
                        var item = new Node(id, name, type, []);
                        int n = Count(); for (int i = 0; i < n; i++) Value(item, node, null, depth + 1);
                        break;
                }
            }
            if (node.Name == "version" && versioned) Int();
            return result;
        }
    }
}

internal static partial class VisionaireCatalog183
{
    // Reuse the existing licensed format map without broadening its visibility.
    internal static (string Name, string Type) RuntimeField184(int id)
    {
        if (id <= 0 || id >= Types.Length || id >= Names.Length || Types[id] == "Unknown")
            throw new InvalidDataException($"尚未支持 Visionaire 字段 {id}。");
        return (Names[id], Types[id]);
    }
}
