using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Static alternative for stripped, self-contained Unity Mono players. This
// edits only an explicitly selected, exact uGUI/TMP label with a byte-exact
// round trip. No script, managed assembly, font or player file is rewritten.
internal static class UnityMenuResource
{
    internal const string Hint="此游戏缺少实时翻译所需的运行库。可在离线预译中为静态菜单添加临时补丁，退出后还原。动态文字和缺字字体仍有限制。";
    internal const int MaxSize=300*1024*1024;
    private const int MaxExpanded=1280*1024*1024;
    private static readonly Regex Scene=new(@"^level[0-9]{1,5}$",RegexOptions.CultureInvariant);
    private static readonly object Gate=new();
    private static readonly Dictionary<string,(long Length,long Stamp,bool Stripped)> known=new(StringComparer.OrdinalIgnoreCase);
    internal static bool Supports(GameInfo info)=>Supports(info,false);
    private static bool Supports(GameInfo info,bool refresh)
    {
        if(info.Engine!="Unity Mono"||info.AdapterId!="unity-mono")return false;
        try
        {
            var game=UnityEmbeddedAdapter.Detect(info.ExePath);
            if(game is not {Backend:"Mono"}||File.Exists(Path.Combine(game.Root,"doorstop_config.ini"))||
               Directory.Exists(Path.Combine(game.Root,"BepInEx"))||Directory.Exists(Path.Combine(game.Root,"MelonLoader"))||
               UnityEmbeddedAdapter.HasRecord(info.ExePath))return false;
            string path=Path.Combine(game.DataRoot,"data.unity3d");
            if(!File.Exists(path)||new FileInfo(path).Length is <128 or >MaxSize)return false;
            AppDataPaths.RejectReparsePoints(path);
            using var file=File.OpenRead(path);
            Span<byte> tag=stackalloc byte[8];file.ReadExactly(tag);
            if(!tag.SequenceEqual("UnityFS\0"u8))return false;
            var library=new FileInfo(Path.Combine(game.DataRoot,"Managed","mscorlib.dll"));
            if(!library.Exists)return false;
            long length=library.Length,stamp=library.LastWriteTimeUtc.Ticks;
            if(!refresh)
            {
                lock(Gate)if(known.TryGetValue(library.FullName,out var result)&&result.Length==length&&result.Stamp==stamp)
                    return result.Stripped;
            }
            bool stripped=false;
            try{UnityEmbeddedAdapter.CheckBundledMonoProfile(game);}
            catch(EmbeddedCompatibilityException){stripped=true;}
            lock(Gate)
            {
                if(known.Count>=256)known.Clear();
                known[library.FullName]=(length,stamp,stripped);
            }
            return stripped;
        }
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    internal static void Prepare(GameInfo info,IReadOnlyDictionary<string,string> map,ScenarioFilePatch plan,CancellationToken token)
    {
        if(!Supports(info,true))throw new InvalidDataException();
        var game=UnityEmbeddedAdapter.Detect(info.ExePath)!;
        var file=Path.Combine(game.DataRoot,"data.unity3d");
        var raw=File.ReadAllBytes(file);
        var targets=new Dictionary<(string,long),string>();
        var result=Process(game,raw,map,targets,token);
        if(result==null)return;
        Process(game,result,null,targets,token);
        if(targets.Count!=0)throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        plan.Add(file,raw,result);
    }

    private static byte[]? Process(UnityEmbeddedGame game,byte[] raw,IReadOnlyDictionary<string,string>? map,
        Dictionary<(string,long),string> targets,CancellationToken token)
    {
        if(raw.Length is <128 or >MaxExpanded)throw new InvalidDataException();
        var manager=new AssetsManager{UseQuickLookup=true,UseTemplateFieldCache=true,UseMonoTemplateFieldCache=true};
        try
        {
            manager.LoadClassPackage(Path.Combine(AppContext.BaseDirectory,"adapters","unity","classdata.tpk"));
            manager.MonoTempGenerator=new MonoCecilTempGenerator(Path.Combine(game.DataRoot,"Managed"));
            using var stream=new MemoryStream(raw,false);
            var bundle=manager.LoadBundleFile(stream,Path.Combine(game.DataRoot,"data.unity3d"),false);
            var contents=bundle.file.BlockAndDirInfo;
            if(bundle.file.DataIsCompressed||contents.DirectoryInfos.Count>2048)throw new InvalidDataException();
            long expanded=0;
            foreach(var block in contents.BlockInfos)
                if((expanded=checked(expanded+block.DecompressedSize))>MaxExpanded||block.DecompressedSize>64L*1024*1024&&(block.Flags&63)!=0)
                    throw new InvalidDataException();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int visited=0;
            for(int i=0;i<contents.DirectoryInfos.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var entry=contents.DirectoryInfos[i];
                if(!names.Add(entry.Name)||entry.Offset<0||entry.DecompressedSize<0||entry.Offset>expanded-entry.DecompressedSize)throw new InvalidDataException();
                if(!entry.IsSerialized||!Scene.IsMatch(entry.Name))continue;
                var instance=manager.LoadAssetsFileFromBundle(bundle,i,false);
                if(instance.file.Header.Endianness||instance.file.Header.Version is not (21 or 22))continue;
                manager.LoadClassDatabaseFromPackage(instance.file.Metadata.UnityVersion);
                var scripts=new UnityScriptResolver(manager,instance);
                bool changed=false;
                foreach(var asset in instance.file.AssetInfos)
                {
                    token.ThrowIfCancellationRequested();
                    if(++visited>500000)throw new InvalidDataException();
                    if(asset.TypeId!=114||asset.ByteSize is <48 or >1048576)continue;
                    var id=(entry.Name,asset.PathId);
                    if(map==null&&!targets.ContainsKey(id))continue;
                    AssetTypeValueField value;
                    try{value=UnityObjectReader.ReadObject(manager,instance,asset);}
                    catch(Exception e)when(e is IOException or ArgumentException or InvalidDataException or IndexOutOfRangeException or NullReferenceException){continue;}
                    var field=UnityCatalogPlaceholder.Component(scripts,value) switch
                    {
                        "UnityEngine.UI|UnityEngine.UI|Text"=>"m_Text",
                        "Unity.TextMeshPro|TMPro|TextMeshProUGUI"=>"m_text",
                        _=>""
                    };
                    if(field.Length==0||value.Children.Count(c=>c.FieldName==field)!=1)continue;
                    var label=value[field];
                    if(label.TemplateField.ValueType!=AssetValueType.String)continue;
                    string source=label.AsString;
                    if(map==null)
                    {
                        if(source!=targets[id])throw new InvalidDataException();
                        targets.Remove(id);continue;
                    }
                    if(source.Length is 0 or >6000||!map.TryGetValue(source,out string? text)||string.IsNullOrWhiteSpace(text)||
                       source==text||text.Length>6000||text.Contains('\0')||!TranslationWorkspaceStore.Valid(source,text,EmbeddedTextSyntax.Generic))continue;
                    var reader=instance.file.Reader;
                    reader.Position=asset.GetAbsoluteByteOffset(instance.file);
                    var before=reader.ReadBytes((int)asset.ByteSize);
                    if(!before.AsSpan().SequenceEqual(value.WriteToByteArray(false)))continue;
                    label.AsString=text;
                    asset.SetNewData(value);
                    if(targets.Count>=10000||!targets.TryAdd(id,text))throw new InvalidDataException();
                    changed=true;
                }
                if(changed)entry.SetNewData(instance.file);
            }
            if(map==null||targets.Count==0)return null;
            // Keep the expanded player archive off the managed heap. A
            // temporary stream is removed by the OS even after cancellation.
            var tmp=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
            using var unpacked=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
            using var plain=new AssetsFileWriter(unpacked);
            bundle.file.Write(plain,0);
            token.ThrowIfCancellationRequested();
            if(unpacked.Length>MaxExpanded)throw new InvalidDataException();
            unpacked.Position=0;
            var fresh=new AssetBundleFile();
            using var input=new AssetsFileReader(unpacked);
            fresh.Read(input);
            using var output=new MemoryStream();
            using var writer=new AssetsFileWriter(output);
            fresh.Pack(writer,AssetBundleCompressionType.LZ4,true,null);
            if(output.Length>MaxSize)throw new InvalidDataException();
            return output.ToArray();
        }
        finally{manager.UnloadAll(true);}
    }
}
