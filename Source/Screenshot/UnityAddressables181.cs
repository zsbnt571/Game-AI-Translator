using System.Buffers.Binary;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class UnityAddressables181
{
    // Ordering evidence only. The actual asset bytes still provide text, hashes
    // and locations; neither catalog addresses nor dependency names are dialogue.
    internal static HashSet<string> TextBundles(string dataRoot,string[] candidates,CancellationToken token,Action<string> issue)
    {
        var chosen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string root=Path.Combine(dataRoot,"StreamingAssets","aa");if(!Directory.Exists(root))return chosen;
        var byName=candidates.GroupBy(Path.GetFileName,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key!,g=>g.ToArray(),StringComparer.OrdinalIgnoreCase);
        foreach(string file in UnityEmbeddedCatalog.SafeFiles(root,token,()=>issue("Addressables 目录遍历未完成")).Where(f=>Path.GetFileName(f).Equals("catalog.json",StringComparison.OrdinalIgnoreCase)).Take(16))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if(new FileInfo(file).Length>64*1024*1024){issue("Addressables 索引超过读取上限");continue;}
                using var input=File.OpenRead(file);using var doc=JsonDocument.Parse(input);var json=doc.RootElement;
                if(!json.TryGetProperty("m_EntryDataString",out var entryString)||!json.TryGetProperty("m_BucketDataString",out var bucketString))continue;
                byte[] entries=Convert.FromBase64String(entryString.GetString()!),buckets=Convert.FromBase64String(bucketString.GetString()!);
                int Int(byte[] bytes,int at){if(at<0||at>bytes.Length-4)throw new InvalidDataException();return BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at,4));}
                int count=Int(entries,0);if(count<0||count>1_000_000||entries.Length!=4L+count*28)throw new InvalidDataException();
                int bucketCount=Int(buckets,0);if(bucketCount<0||bucketCount>1_000_000)throw new InvalidDataException();
                var ids=json.GetProperty("m_InternalIds").EnumerateArray().Select(x=>x.GetString()??"").ToArray();
                var providers=json.GetProperty("m_ProviderIds").EnumerateArray().Select(x=>x.GetString()??"").ToArray();
                var types=json.GetProperty("m_resourceTypes").EnumerateArray().Select(x=>x.GetProperty("m_ClassName").GetString()).ToArray();
                var bucketRows=new int[bucketCount][];int offset=4;
                for(int b=0;b<bucketCount;b++)
                {
                    token.ThrowIfCancellationRequested();int size=Int(buckets,offset+4);offset+=8;
                    if(size<0||size>count||offset+size*4L>buckets.Length)throw new InvalidDataException();
                    var rows=new int[size];for(int j=0;j<size;j++){int row=Int(buckets,offset);offset+=4;if(row<0||row>=count)throw new InvalidDataException();rows[j]=row;}bucketRows[b]=rows;
                }
                if(offset!=buckets.Length)throw new InvalidDataException();
                int E(int row,int col)=>Int(entries,4+row*28+col*4);
                for(int row=0;row<count;row++)if(E(row,0)<0||E(row,0)>=ids.Length||E(row,1)<0||E(row,1)>=providers.Length||E(row,2)<-1||E(row,2)>=bucketCount||E(row,6)<0||E(row,6)>=types.Length)throw new InvalidDataException();
                var todo=new Stack<int>(Enumerable.Range(0,count).Where(i=>types[E(i,6)]=="UnityEngine.TextAsset"));var seen=new HashSet<int>();
                while(todo.TryPop(out int row))
                {
                    token.ThrowIfCancellationRequested();if(!seen.Add(row))continue;
                    if(providers[E(row,1)].Contains("AssetBundleProvider",StringComparison.Ordinal))
                    {
                        string name=ids[E(row,0)].Replace('\\','/').Split('/').Last();
                        if(byName.TryGetValue(name,out var paths)&&paths.Length==1)chosen.Add(paths[0]);
                        else if(paths is {Length:>1})issue("Addressables 依赖存在同名文件，未猜测其对应关系");
                    }
                    int dependency=E(row,2);if(dependency>=0)foreach(int child in bucketRows[dependency])todo.Push(child);
                }
            }
            catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException or ArgumentException)
            {issue("Addressables 索引格式未完整识别，继续按资源结构扫描");}
        }
        return chosen;
    }
}
