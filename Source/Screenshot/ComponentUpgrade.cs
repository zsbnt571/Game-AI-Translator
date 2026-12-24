using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Only the adapter can supply the list of owned destinations and their
// authenticated pre-update digests. No directory scan or profile copy.
internal static class ComponentUpgrade
{
    internal sealed record Change(string Path,string? Before,Action<string>? Stage)
    {
        internal static Change Remove(string path,string before)=>new(path,before,null);
        internal static Change Copy(string path,string? before,string source)=>new(path,before,p=>File.Copy(source,p));
        internal static Change Bytes(string path,string? before,byte[] bytes)=>new(path,before,p=>File.WriteAllBytes(p,bytes));
        internal static Change Record<T>(string path,string? before,T value)=>Bytes(path,before,JsonSerializer.SerializeToUtf8Bytes(value));
    }
    private sealed record Prepared(Change Item,string Next,string Old,string? After);
    internal static void Apply(IEnumerable<Change> changes,Action stopped,Func<bool> verify)
    {
        var prepared=new List<Prepared>();
        var committed=new Stack<Prepared>();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string? Digest(string path)=>LibraryComponentInventory.Digest(path);
        static void Require(bool ok)
        {
            if(!ok)throw new IOException("翻译组件被其他程序改变，已保留文件。");
        }
        stopped();
        try
        {
            foreach(var change in changes)
            {
                AppDataPaths.RejectReparsePoints(change.Path);
                Require(paths.Add(Path.GetFullPath(change.Path))&&Digest(change.Path)==change.Before);
                string name=change.Path+".fusion-"+Guid.NewGuid().ToString("N");
                string next=name+".tmp",old=name+".bak";
                if(change.Stage==null){Require(change.Before!=null);prepared.Add(new(change,next,old,null));continue;}
                change.Stage(next);
                var after=LibraryComponentInventory.Hash(next);
                prepared.Add(new(change,next,old,after));
            }
            stopped();
            foreach(var p in prepared)
            {
                Require(Digest(p.Item.Path)==p.Item.Before&&Digest(p.Next)==p.After);
                if(p.After==p.Item.Before)continue;
                if(p.After==null)File.Move(p.Item.Path,p.Old);
                else if(p.Item.Before==null)File.Move(p.Next,p.Item.Path);
                else File.Replace(p.Next,p.Item.Path,p.Old);
                committed.Push(p);
                Require(Digest(p.Item.Path)==p.After&&Digest(p.Old)==p.Item.Before);
            }
            Require(verify());
        }
        catch
        {
            // On a concurrent edit leave both the foreign file and the backup.
            foreach(var p in committed)
                try
                {
                    if(Digest(p.Item.Path)!=p.After)continue;
                    if(p.Item.Before==null)File.Delete(p.Item.Path);
                    else if(Digest(p.Old)==p.Item.Before)
                    {
                        if(p.After==null)File.Move(p.Old,p.Item.Path);
                        else File.Replace(p.Old,p.Item.Path,null);
                    }
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException)
                {AppLog.Write("component-recovery",e.GetType().Name);}
            throw;
        }
        finally
        {
            foreach(var p in prepared)if(p.After!=null)Discard(p.Next,p.After);
        }
        foreach(var p in committed)if(p.Item.Before!=null)Discard(p.Old,p.Item.Before);
    }
    private static void Discard(string path,string digest)
    {
        try{if(LibraryComponentInventory.Digest(path)==digest)File.Delete(path);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        {AppLog.Write("component-recovery",e.GetType().Name);}
    }
}
