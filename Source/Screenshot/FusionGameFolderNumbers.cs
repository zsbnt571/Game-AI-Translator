using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal static partial class FusionGameFolders
{
    private static string Number(int n) => n is >=1 and <=999999
        ? n.ToString("D6",CultureInfo.InvariantCulture)
        : throw new IOException("没有可用的游戏资料夹编号。");

    internal static string FolderNumber(string name) => Suffix.Match(name).Groups[1].Value;
    private static string Retitle(string name,string number) => name[..^Suffix.Match(name).Length]+" ["+number+"]";

    private static ILookup<string,string> OccupiedNumbers() =>
        Directory.EnumerateFileSystemEntries(GamesRoot).Select(f=>Path.GetFileName(f)!)
            .Where(n=>Suffix.IsMatch(n)).ToLookup(FolderNumber,StringComparer.Ordinal);

    // Homes retains retired identities too. Do not recycle a removed game's number.
    // A first-time copy can be retried before its index has been written.
    private sealed class Sequence(Index index)
    {
        private int last=Math.Max(index.LastNumber,index.Homes.Values.Select(n=>int.Parse(FolderNumber(n),CultureInfo.InvariantCulture)).DefaultIfEmpty().Max());
        private ILookup<string,string>? taken;
        internal string Allocate(string exe,string id,bool shared)
        {
            taken??=OccupiedNumbers();
            var title=BaseName(exe,shared);
            while(true)
            {
                var number=Number(++last);
                var name=title+" ["+number+"]";
                var folder=Path.Combine(GamesRoot,name);
                AppDataPaths.RejectReparsePoints(folder);
                if(!taken.Contains(number)&&!File.Exists(folder)&&!Directory.Exists(folder))return name;
                if(taken[number].Count()==1&&Directory.Exists(folder)&&SameOwner(folder,id))return name;
            }
        }
    }

    // Preserve the original encodings of timestamps, framing values and unknown fields.
    // Re-encoding the whole card as a JSON tree can produce unnecessary .previous files.
    private static byte[] UpdateReferences(byte[] data,string number,string link)
    {
        var reader=new Utf8JsonReader(data);
        using var output=new MemoryStream(data.Length);
        int start=0,fields=0;
        while(reader.Read())
        {
            if(reader.CurrentDepth!=1||reader.TokenType!=JsonTokenType.PropertyName)continue;
            var field=reader.GetString();
            if(field is not ("FolderId" or "TranslationFolder"))continue;
            if(!reader.Read()||reader.TokenType!=JsonTokenType.String)
                throw new InvalidDataException("游戏资料夹索引无效。");
            output.Write(data,start,checked((int)reader.TokenStartIndex)-start);
            output.Write(JsonSerializer.SerializeToUtf8Bytes(field=="FolderId"?number:link,Indented));
            start=checked((int)reader.BytesConsumed);
            fields++;
        }
        if(fields!=2)throw new InvalidDataException("游戏资料夹索引无效。");
        output.Write(data,start,data.Length-start);
        return output.ToArray();
    }

    // The v1 index is the recovery plan until every move and card update succeeds.
    // There are no cycles: source suffixes have ten digits, destinations have six.
    // Only folder names and two fields in game.json change, never text payloads.
    private static Index Renumber(Index legacy)
    {
        var next=new Index(2,new(),new(legacy.TextOwners));
        var occupied=OccupiedNumbers();
        var moves=new List<(string Id,string Source,string Destination)>();
        var names=new Dictionary<string,string>(IgnoreCase);
        foreach(var (id,original) in legacy.Homes)
        {
            string old=FolderNumber(original),number=Number(next.Homes.Count+1);
            var candidates=occupied[old].Concat(occupied[number]).Take(2).ToArray();
            if(candidates.Length!=1||candidates[0].Length>80)
                throw new IOException(UiLanguage.Text("无法核实游戏资料夹的归属，已保留原数据。")+" "+original);
            string found=candidates[0],source=Path.Combine(GamesRoot,found);
            string name=Retitle(found,number),destination=Path.Combine(GamesRoot,name);
            AppDataPaths.RejectReparsePoints(source);
            AppDataPaths.RejectReparsePoints(destination);
            if(!Directory.Exists(source)||!ValidCard(source,id,old,source==destination?number:null))
                throw new IOException(UiLanguage.Text("无法核实游戏资料夹的归属，已保留原数据。")+" "+original);
            next.Homes.Add(id,name);
            names.Add(old,name);
            moves.Add((id,source,destination));
        }

        // All owners and shared translation references must be resolvable before moving anything.
        var newNames=next.Homes.Values.ToHashSet(IgnoreCase);
        var changes=new List<(string Id,string Path,string Number,string Link)>();
        foreach(var (id,source,destination) in moves)
        {
            var number=FolderNumber(next.Homes[id]);
            var card=JsonNode.Parse(AtomicDataRead.SnapshotText(Path.Combine(source,"game.json")))!.AsObject();
            var link=card["TranslationFolder"]?.GetValue<string>()??"";
            string linkedNumber=FolderNumber(link);
            if(!names.TryGetValue(linkedNumber,out var updated))
            {
                if(!newNames.Contains(link))
                    throw new IOException("译文归属记录无效。");
                updated=link;
            }
            if(card["FolderId"]!.GetValue<string>()==number&&link==updated)continue;
            changes.Add((id,Path.Combine(destination,"game.json"),number,updated));
        }
        foreach(var (id,source,destination) in moves)
        {
            if(source==destination)continue;
            if(!SameOwner(source,id))throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
            Directory.Move(source,destination);
        }
        foreach(var (id,path,number,link) in changes)
        {
            if(!ValidCard(Path.GetDirectoryName(path)!,id,FolderNumber(legacy.Homes[id]),number))
                throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
            var data=System.Text.Encoding.UTF8.GetBytes(AtomicDataRead.SnapshotText(path));
            TranslationStorage.WriteBytes(path,UpdateReferences(data,number,link));
        }
        foreach(var (id,name) in next.Homes)
            if(!SameOwner(Path.Combine(GamesRoot,name),id))throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
        TranslationStorage.WriteJson(FolderIndex,next);
        return next;
    }
}

