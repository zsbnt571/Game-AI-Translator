using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class CatalogMoveHistory
{
    // Older Move rewrote only these four fields. A later pause, edit, retry or
    // even one additional receipt invalidates the proof. Never resume any job.
    internal static CatalogJob182[] Restore(string path,CatalogJob182[] jobs)
    {
        var directory=Path.Combine(AppDataPaths.Root,"relocation-backups");
        if(!Directory.Exists(directory)||!File.Exists(Path.Combine(AppDataPaths.Root,"recent-games-v1","games.json")))return jobs;
        var paused=jobs.Where(j=>j.State==CatalogJobState182.Paused&&j.Resource==""&&j.Capability==null).ToArray();
        if(paused.Length==0)return jobs;
        HashSet<string> proven;
        try
        {
            var games=new RecentGameStore().SnapshotAll();
            var byPath=games.ToLookup(g=>g.ExePath,StringComparer.OrdinalIgnoreCase);
            var owners=games.SelectMany(g=>(g.FormerPaths??[]).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(p=>(Path:p,g.Id))).ToLookup(x=>x.Path,StringComparer.OrdinalIgnoreCase);
            var evidence=new Dictionary<string,(HashSet<string> Paths,GameInfo Game,byte[] Bytes,HashSet<CatalogJobState182> States)>();
            foreach(var job in paused)
            {
                var current=byPath[job.Game.ExePath];
                if(current.Count()!=1||current.First().FormerPaths is not {Length:>0} former)continue;
                var paths=former.Where(p=>owners[p].Count()==1&&!byPath.Contains(p))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if(paths.Count>0)evidence[job.Id]=(paths,job.Game,JsonSerializer.SerializeToUtf8Bytes(job,CatalogPersistence182.Json),new());
            }
            if(evidence.Count==0)return jobs;
            AppDataPaths.RejectReparsePoints(directory);
            string prefix=Path.GetFileName(path)+".";
            long remaining=64L*1024*1024;
            foreach(var file in Directory.EnumerateFiles(directory,prefix+"*.bak"))
            {
                var name=Path.GetFileName(file);
                if(name.Length!=prefix.Length+64+4)continue;
                AppDataPaths.RejectReparsePoints(file);
                long size=new FileInfo(file).Length;
                if(size>8*1024*1024||(remaining-=size)<0)return jobs;
                var bytes=File.ReadAllBytes(file);
                if(!name.Equals(prefix+Convert.ToHexString(SHA256.HashData(bytes))+".bak",StringComparison.OrdinalIgnoreCase))return jobs;
                var saved=JsonSerializer.Deserialize<CatalogJobs182.Document>(bytes,CatalogPersistence182.Json);
                if(saved is not {Version:1,Jobs.Length:<=2000})return jobs;
                foreach(var previous in saved.Jobs)
                {
                    if(previous?.Game==null||previous.Id==null||!evidence.TryGetValue(previous.Id,out var item)||
                        !item.Paths.Contains(previous.Game.ExePath))continue;
                    var moved=previous with{Game=item.Game,Resource="",Capability=null,State=CatalogJobState182.Paused};
                    if(item.Bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(moved,CatalogPersistence182.Json)))
                        item.States.Add(previous.State);
                }
            }
            proven=evidence.Where(p=>p.Value.States.SetEquals([CatalogJobState182.Partial])).Select(p=>p.Key).ToHashSet();
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            AppLog.Write("catalog-move",SafeDiagnosticOutput.ExceptionSummary(e));
            return jobs;
        }
        if(proven.Count==0)return jobs;
        GameRelocation.Backup(path);
        return jobs.Select(j=>proven.Contains(j.Id)?j with{State=CatalogJobState182.Partial}:j).ToArray();
    }
}
