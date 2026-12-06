using System.Security.Cryptography;
using System.Text.Json;
using static ScreenshotTranslationUiTester.LibraryComponentInventory;

namespace ScreenshotTranslationUiTester;

internal static class LibraryComponentChanges
{
    private sealed record FileState(string Relative,string? Before,string? After);
    private sealed record Receipt(string Exe,string Phase,FileState[] Files,bool Batch=false);
    private static string Folder(GameInfo game)=>Path.Combine(AppDataPaths.Root,"component-maintenance",GameComponentSafety.Key(game.ExePath));
    private static string Root(GameInfo game)=>Path.GetDirectoryName(Path.GetFullPath(game.ExePath))!;
    private static void Stopped(GameInfo game)
    {
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出此游戏，再准备或恢复翻译组件。"));
    }
    private static void Store(string folder,string exe,string phase,FileState[] files,bool batch)=>
        PortableDataStorage.WriteJson(Path.Combine(folder,"receipt.json"),new Receipt(exe,phase,files,batch));
    private static Receipt Read(string folder,GameInfo game)
    {
        string path=Path.Combine(folder,"receipt.json");AppDataPaths.RejectReparsePoints(path);
        var receipt=JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path))??throw new InvalidDataException();
        if(!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(game.ExePath),receipt.Exe)||receipt.Files.Length is 0 or >1024)
            throw new InvalidDataException();
        return receipt;
    }
    private static string? Last(GameInfo game)
    {
        string root=Folder(game);AppDataPaths.RejectReparsePoints(root);
        if(!Directory.Exists(root))return null;
        foreach(var folder in Directory.EnumerateDirectories(root).OrderDescending(StringComparer.Ordinal))
            if(File.Exists(Path.Combine(folder,"receipt.json"))&&Read(folder,game).Phase is "applied" or "pending")return folder;
        return null;
    }
    internal static bool CanUndo(GameInfo game)=>Last(game)!=null;
    internal static bool CanBatchUndo(GameInfo game)=>Last(game) is {} folder && Read(folder,game).Batch;
    internal static void VerifiedCopy(string from,string to,string digest)
    {
        AppDataPaths.RejectReparsePoints(from);AppDataPaths.RejectReparsePoints(to);
        using(var source=File.OpenRead(from))
        using(var target=new FileStream(to,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {source.CopyTo(target);target.Flush(true);}
        if(Hash(to)!=digest)throw new IOException(UiLanguage.Text("文件核对失败"));
    }
    private static void Replace(string file,string? expected,string? next,string? image)
    {
        if(Digest(file)!=expected)throw new IOException(UiLanguage.Text("组件在更新时已被改变。"));
        if(expected==next)return;
        if(next==null)File.Delete(file);
        else
        {
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                VerifiedCopy(image!,tmp,next);
                if(Digest(file)!=expected)throw new IOException(UiLanguage.Text("组件在更新时已被改变。"));
                File.Move(tmp,file,overwrite:expected!=null);
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        if(Digest(file)!=next)throw new IOException(UiLanguage.Text("文件核对失败"));
    }
    private static List<Change> Plan(Entry entry)
    {
        string exe=entry.Game.ExePath;
        var list=new List<Change>();
        if(entry.Action==Restore && UnityEmbeddedAdapter.Detect(exe) is {} unity && UnityEmbeddedAdapter.ReadLedger(unity) is {} ledger)
        {
            foreach(var item in ledger.Files.Where(x=>x.Owned))
            {
                string path=UnrealGameAdapter.SafePath(unity.Root,item.Path);
                if(!File.Exists(path))continue;
                if(Hash(path)!=item.Hash)throw new IOException(UiLanguage.Text("组件在更新时已被改变。"));
                list.Add(new(path,item.Hash,null));
            }
            string receipt=UnrealGameAdapter.SafePath(unity.Root,".fusion-unity-embedded-install.json");
            list.Add(new(receipt,Hash(receipt),null));return list;
        }
        if(entry.Action!=Update)throw new InvalidOperationException(UiLanguage.Text(Other));
        foreach(string file in entry.Files)
        {
            string name=Path.GetFileName(file);
            string hash=Hash(file);
            if(name==RenpyGameAdapter.ScriptName+"c")
            {
                var info=new FileInfo(file);
                if(info.Length is <62 or >8388608)throw new InvalidDataException(UiLanguage.Text(Other));
                using var input=info.OpenRead();Span<byte> header=stackalloc byte[10];input.ReadExactly(header);
                input.Seek(-16,SeekOrigin.End);Span<byte> md5=stackalloc byte[16];input.ReadExactly(md5);
                if(!header.SequenceEqual("RENPY RPC2"u8)||!RenpyGameAdapter.CompiledSourceMatches(File.ReadAllBytes(file[..^1]),md5))
                    throw new IOException(UiLanguage.Text(Other));
                list.Add(new(file,hash,null));continue;
            }
            byte[] bytes=Latest(entry.Game,name);
            if(name.EndsWith(".lua",StringComparison.OrdinalIgnoreCase)&&name!="main.lua" &&
                !File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes) && !UnrealGameAdapter.KnownPrivateModule(file,hash,bytes))
                throw new IOException(UiLanguage.Text(Other));
            if(Convert.ToHexString(SHA256.HashData(bytes))!=hash)list.Add(new(file,hash,bytes));
        }
        if(entry.Game.AdapterId=="unreal")
        {
            string dir=Path.GetDirectoryName(entry.Files.Single(f=>Path.GetFileName(f)=="main.lua"))!;
            foreach(var module in Lua.Skip(1))
            {
                string path=Path.Combine(dir,module.File);
                if(!File.Exists(path))list.Insert(0,new(path,null,Latest(entry.Game,module.File)));
            }
            list=list.OrderBy(c=>Path.GetFileName(c.Path)=="main.lua").ToList();
        }
        return list;
    }
    internal static void Apply(Entry displayed,bool single)
    {
        WithGame(displayed.Game,()=>
        {
            var game=displayed.Game;
            var entry=Inspect(game);
            if(entry==null||entry.Action!=displayed.Action||entry.Evidence!=displayed.Evidence||entry.Snapshot!=displayed.Snapshot||
               !entry.Files.SequenceEqual(displayed.Files,StringComparer.OrdinalIgnoreCase)||!entry.Batch&&!single)
                throw new IOException(UiLanguage.Text("组件在更新时已被改变。"));
            if(Last(game) is {} prior && Read(prior,game).Phase=="pending")throw new IOException(UiLanguage.Text("请先撤销上次操作"));
            var changes=Plan(entry);if(changes.Count==0)return;
            string folder=Path.Combine(Folder(game),DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff")+"-"+Guid.NewGuid().ToString("N"));
            AppDataPaths.RejectReparsePoints(folder);Directory.CreateDirectory(folder);
            var states=new List<FileState>();
            for(int i=0;i<changes.Count;i++)
            {
                var c=changes[i];string relative=Path.GetRelativePath(Root(game),c.Path);
                string path=UnrealGameAdapter.SafePath(Root(game),relative);
                if(c.Before!=null)VerifiedCopy(path,Path.Combine(folder,i+".before"),c.Before);
                string? after=null;
                if(c.Next!=null)
                {
                    after=Convert.ToHexString(SHA256.HashData(c.Next));
                    string image=Path.Combine(folder,i+".after");
                    using(var f=new FileStream(image,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(c.Next);f.Flush(true);}
                    if(Hash(image)!=after)throw new IOException(UiLanguage.Text("文件核对失败"));
                }
                states.Add(new(relative,c.Before,after));
            }
            var files=states.ToArray();
            Store(folder,game.ExePath,"pending",files,entry.Batch);
            try
            {
                Stopped(game);
                for(int i=0;i<files.Length;i++)
                    Replace(UnrealGameAdapter.SafePath(Root(game),files[i].Relative),files[i].Before,files[i].After,Path.Combine(folder,i+".after"));
                Store(folder,game.ExePath,"applied",files,entry.Batch);
            }
            catch{Reverse(game,folder);throw;}
        });
    }
    private static void Reverse(GameInfo game,string folder)
    {
        var receipt=Read(folder,game);var files=receipt.Files;Stopped(game);
        foreach(var (file,index) in files.Select((f,i)=>(f,i)))
        {
            string path=UnrealGameAdapter.SafePath(Root(game),file.Relative);
            var hash=Digest(path);
            if(hash!=file.Before&&hash!=file.After||file.Before!=null&&Hash(Path.Combine(folder,index+".before"))!=file.Before)
                throw new IOException(UiLanguage.Text("文件核对失败"));
        }
        for(int i=files.Length-1;i>=0;i--)
        {
            var state=files[i];string path=UnrealGameAdapter.SafePath(Root(game),state.Relative);
            if(Digest(path)!=state.Before)Replace(path,state.After,state.Before,Path.Combine(folder,i+".before"));
        }
        Store(folder,game.ExePath,"undone",files,receipt.Batch);
    }
    internal static void Undo(GameInfo game)=>WithGame(game,()=>
    {
        if(Last(game) is {} folder)Reverse(game,folder);
    });
    private static void WithGame(GameInfo game,Action action)
    {
        using var mutex=new Mutex(false,@"Local\Fusion.ComponentMaintenance."+GameComponentSafety.Key(game.ExePath));
        try{if(!mutex.WaitOne(0))throw new IOException(UiLanguage.Text("组件正在使用"));}catch(AbandonedMutexException){}
        try{Stopped(game);action();}finally{mutex.ReleaseMutex();}
    }
}
