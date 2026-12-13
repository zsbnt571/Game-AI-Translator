using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal interface IResumableTranslationMailbox : IEmbeddedTranslationConnection
{
    TranslationMailbox Mailbox { get; }
    void Remember(GameInfo game);
}

internal sealed class TranslationMailbox : IDisposable
{
    internal sealed record Record(string Game,string Adapter,string Directory,string Image,int Pid,long Started,string Secret,int Next,string? Pipe=null);
    private const int Block=65536;
    private FileStream? owner;
    private Record? record;
    private string file="";
    private bool detached;
    internal bool KeepPeer=>detached;
    internal bool Armed=>owner!=null;
    internal Record ResumeRecord=>record??throw new InvalidOperationException();
    internal int FirstId {get;private set;}

    internal static string PathFor(string exe)=>Path.Combine(AppDataPaths.Root,"translation-reconnect",
        GameCharacterBinding.Hash(Path.GetFullPath(exe).ToUpperInvariant())+".json");

    private static void CheckPath(string path)
    {
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("游戏通信目录包含链接，未启动。");
    }
    private static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or CryptographicException or
        FormatException or JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception;
    private static Record? Read(string path,string exe)
    {
        if(!File.Exists(path))return null;
        CheckPath(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length is <1 or >32768)return null;
        var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
        var data=ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);
        var r=JsonSerializer.Deserialize<Record>(data);
        if(r==null||!StringComparer.OrdinalIgnoreCase.Equals(r.Game,Path.GetFullPath(exe))||
            r.Next<=0||r.Secret is not {Length:64}||!r.Secret.All(Uri.IsHexDigit)||!Path.IsPathFullyQualified(r.Directory))return null;
        CheckPath(r.Directory);
        if(r.Pipe==null&&!Directory.Exists(r.Directory))return null;
        using var peer=Process.GetProcessById(r.Pid);
        if(peer.HasExited||peer.StartTime.ToUniversalTime().Ticks!=r.Started||
            !StringComparer.OrdinalIgnoreCase.Equals(peer.MainModule?.FileName,r.Image))return null;
        return r;
    }
    internal static bool HasPeer(string exe)
    {
        try{return Read(PathFor(exe),exe)!=null;}catch(Exception e)when(Expected(e)){return false;}
    }
    private void Lock(string exe)
    {
        file=PathFor(exe);CheckPath(file);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        CheckPath(file+".owner");owner=new FileStream(file+".owner",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    private void Store(Record value)
    {
        byte[] encrypted=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value),null,DataProtectionScope.CurrentUser);
        TranslationStorage.WriteBytes(file,encrypted);
        record=value;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal void Arm(GameInfo game,Process process,string folder,string secret,int lastId,string? pipe=null)
    {
        if(Armed||process.HasExited)return;
        try
        {
            Lock(game.ExePath);CheckPath(folder);
            var image=process.MainModule?.FileName??throw new IOException("游戏进程不匹配。");
            Store(new(Path.GetFullPath(game.ExePath),game.AdapterId!,folder,image,process.Id,
                process.StartTime.ToUniversalTime().Ticks,secret,checked(lastId+Block),pipe));
        }
        catch(Exception e)when(Expected(e))
        {
            owner?.Dispose();owner=null;
            AppLog.Write("translation-reconnect",SafeDiagnosticOutput.ExceptionSummary(e));
        }
    }
    internal static TranslationMailbox Open(GameInfo game)
    {
        var slot=new TranslationMailbox();
        try
        {
            slot.Lock(game.ExePath);
            var r=Read(slot.file,game.ExePath);
            if(r==null||r.Adapter!=game.AdapterId)throw new IOException("未找到可重连的游戏组件；请保存后重新从新版启动一次游戏。");
            slot.FirstId=r.Next;slot.Store(r with{Next=checked(r.Next+Block)});
            return slot;
        }
        catch{slot.owner?.Dispose();throw;}
    }
    // Reserve a new range before using its first number. A crashed host can
    // leave one request or reply in the mailbox; its ID must never be reused.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal int Advance(ref int sequence)
    {
        if(record!=null&&Armed&&sequence+1>=record.Next)Store(record with{Next=checked(record.Next+Block)});
        return checked(++sequence);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal void Detach(){detached=Armed;}
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal void Forget()
    {
        if(owner==null)return;
        try{File.Delete(file);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){AppLog.Write("translation-reconnect",SafeDiagnosticOutput.ExceptionSummary(e));}
        finally{owner.Dispose();owner=null;record=null;detached=false;}
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void Dispose()
    {
        if(detached){owner?.Dispose();owner=null;return;}
        Forget();
    }
}
