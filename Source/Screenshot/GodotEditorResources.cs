using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed class GodotEditorResources
{
    private readonly HashSet<string> roots=new(StringComparer.Ordinal);
    private readonly HashSet<string> tools=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> remaps=new(StringComparer.Ordinal);
    private readonly Dictionary<string,HashSet<string>> edges=new(StringComparer.Ordinal);
    private readonly HashSet<string> editorDependencies=new(StringComparer.Ordinal);
    private readonly HashSet<string> live=new(StringComparer.Ordinal);
    private static readonly Regex PathToken=new(@"res://(?<path>[^""'\x00-\x1f<>]{1,400}?\.(?:tscn|scn|gd|gdc|tres|res|po|cfg))\b",RegexOptions.CultureInvariant);
    private static string Logical(string path)=>path.EndsWith(".gdc",StringComparison.Ordinal)?path[..^1]:path;
    private static string Addon(string name)=>name.StartsWith("addons/",StringComparison.Ordinal)&&name.IndexOf('/',7) is >=8 and var end?name[..end]:"";
    internal void Inspect(string path,byte[] bytes)
    {
        string ext=Path.GetExtension(path),owner=Logical(path),addon=Addon(path);
        if(ext is ".remap" or ".import")
        {
            string to=Regex.Match(Encoding.UTF8.GetString(bytes),@"(?m)^\s*path\s*=\s*""res://([^""\r\n]+)""").Groups[1].Value;
            if(to.Length>0)remaps[to]=Logical(path[..^ext.Length]);
            return;
        }
        if(path.EndsWith("/plugin.cfg",StringComparison.Ordinal)&&addon.Length>0)
        {
            string cfg=Encoding.UTF8.GetString(bytes);
            if(Regex.IsMatch(cfg,@"(?ms)^\s*\[plugin\]\s*.*?^\s*script\s*="))roots.Add(addon);
            return;
        }
        if(bytes.AsSpan().StartsWith("RSCC"u8))bytes=GodotResourceCompression.Unwrap(bytes);
        string scan;
        if(ext==".gdc")
        {
            var body=GodotScriptCatalog.TokenBuffer(bytes,out int version);
            if(body==null)return;
            int offset = version == 100 ? 20 : 16;
            if (body.Length < offset) return;
            uint identifiers = BinaryPrimitives.ReadUInt32LittleEndian(body);
            for (uint index = 0; index < identifiers; index++)
            {
                if (body.Length - offset < 4) return;
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset));
                offset += 4;
                if (length > (body.Length - offset) / 4) return;
                var chars = body.AsSpan(offset, (int)length * 4);
                if (EncodedName(chars, "@tool")) tools.Add(owner);
                if (addon.Length > 0 && EncodedName(chars, "EditorPlugin"))
                {
                    roots.Add(addon);
                    tools.Add(owner);
                }
                offset += chars.Length;
            }
            scan=Encoding.Latin1.GetString(body);
        }
        else
        {
            scan=Encoding.UTF8.GetString(bytes);
            if(ext==".gd")
            {
                if(Regex.IsMatch(scan,@"(?m)^\s*(?:@tool|tool)\s*(?:#[^\r\n]*)?$"))tools.Add(owner);
                if(addon.Length>0&&Regex.IsMatch(scan,@"(?m)^\s*extends\s+EditorPlugin\b")){roots.Add(addon);tools.Add(owner);}
            }
        }
        foreach(Match match in PathToken.Matches(scan))
        {
            string target=Logical(match.Groups["path"].Value);
            if(path is "project.godot" or "project.binary"&&target.EndsWith("/plugin.cfg",StringComparison.Ordinal))
            {string root=Addon(target);if(root.Length>0)roots.Add(root);continue;}
            if(!edges.TryGetValue(owner,out var next))edges[owner]=next=new(StringComparer.Ordinal);
            next.Add(target);
        }
    }
    private static bool EncodedName(ReadOnlySpan<byte> bytes, string name)
    {
        if (bytes.Length != name.Length * 4) return false;
        for (int i = 0; i < name.Length; i++)
            if ((BinaryPrimitives.ReadUInt32LittleEndian(bytes[(i * 4)..]) ^ 0xb6b6b6b6u) != name[i]) return false;
        return true;
    }
    internal void Finish()
    {
        string Resolve(string path)=>remaps.GetValueOrDefault(path)??path;
        var graph=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        foreach(var (raw,refs) in edges)
        {
            string name=Resolve(raw);
            if(!graph.TryGetValue(name,out var next))graph[name]=next=new(StringComparer.Ordinal);
            next.UnionWith(refs.Select(Resolve));
        }
        void Visit(IEnumerable<string> seeds, HashSet<string> visited)
        {
            var work = new Stack<string>(seeds);
            while (work.TryPop(out var path))
            {
                if (visited.Add(path) && graph.TryGetValue(path, out var next))
                    foreach (string target in next) work.Push(target);
            }
        }

        Visit(graph.Keys.Where(path => tools.Contains(path) || roots.Contains(Addon(path))), editorDependencies);
        Visit(graph.Keys.Where(path => !editorDependencies.Contains(path) && !roots.Contains(Addon(path)) && !tools.Contains(path)), live);

    }
    internal bool EditorOnly(string physical)
    {
        string logical=remaps.GetValueOrDefault(physical)??Logical(physical);
        return tools.Contains(logical)||(editorDependencies.Contains(logical)||roots.Contains(Addon(logical)))&&!live.Contains(logical);
    }
}
