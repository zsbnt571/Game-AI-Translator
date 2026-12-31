using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Channel = ScreenshotTranslationUiTester.GalRuntimeConnection.Channel;

namespace ScreenshotTranslationUiTester;

// This is a local preference for a built-in provider source. The provider
// must still announce a matching source for the current game process.
// Keep paths, original text, translations and runtime locations out of it.
internal sealed class GalSourcePreference
{
    private readonly string file;
    private readonly byte[] scope;
    private Channel? selected;
    private long awaiting;
    private bool answered,ambiguous;
    internal string PlayerKey=>Convert.ToHexString(scope);
    internal Channel? Previous { get; private set; }

    private GalSourcePreference(string path,byte[] binding)
    {
        file=path;
        scope=binding;
        Previous=Read();
    }

    // A fresh profile must be able to reach the title even when there is
    // no local cache, or when local user protection is unavailable.
    private static bool Optional(Exception ex)=>ex is IOException or UnauthorizedAccessException
        or CryptographicException or ArgumentException or NotSupportedException or JsonException
        or System.Security.SecurityException;

    private static void CheckPath(string path)
    {
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Linked preference path");
    }

    internal static GalSourcePreference? Open(string root,string exe,string provider)
    {
        try
        {
            var image=new FileInfo(exe);
            var location=Path.GetFullPath(root);
            var player=image.FullName;
            if(player.StartsWith(@"\\",StringComparison.Ordinal)||location.StartsWith(@"\\",StringComparison.Ordinal))return null;
            if(!image.Exists||image.Length<=0||image.Length>128*1024*1024)return null;
            CheckPath(player);
            using var stream=File.Open(player,FileMode.Open,FileAccess.Read,FileShare.Read);
            // The key isolates files. It never enables a game or selects an engine.
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(player)));
            string file=Path.Combine(location,"gal-sources",key+".bin");
            CheckPath(file);
            var digest=Convert.ToHexString(SHA256.HashData(stream));
            var binding=JsonSerializer.SerializeToUtf8Bytes(new object[]{
                "Fusion.GalSource.1",location,provider,key,image.Length,image.LastWriteTimeUtc.Ticks,digest
            });
            return new(file,SHA256.HashData(binding));
        }
        catch(Exception ex)when(Optional(ex)){return null;}
    }

    private Channel? Read()
    {
        if(!File.Exists(file))return null;
        try
        {
            using var input=File.OpenRead(file);
            if(input.Length is <1 or >4096)return null;
            byte[] bytes=new byte[(int)input.Length];
            input.ReadExactly(bytes);
            byte[] decoded=ProtectedData.Unprotect(bytes,scope,DataProtectionScope.CurrentUser);
            try
            {
                using var value=JsonDocument.Parse(decoded);
                return Channel.Parse(value.RootElement);
            }
            finally{CryptographicOperations.ZeroMemory(decoded);}
        }
        catch(Exception ex)when(Optional(ex)){return null;}
    }

    // Ignore order: a first reply can reach the provider before the UI
    // publishes its selection. Registration alone never creates a preference.
    internal void Select(Channel? value)
    {
        if(ambiguous)return;
        if(value==null||selected!=null&&value!=selected)
        {
            ambiguous=true;
            Clear();
            return;
        }
        if(Previous!=null&&Previous!=value){Clear();answered=false;}
        selected=value;
        SaveIfReady();
    }

    // A pipe write does not prove that the provider kept the response.
    // At most one exchange is outstanding. Only its immediate successor
    // in the same source generation can confirm it.
    internal void Sent(long number)=>awaiting=number;

    internal void NextPacket(JsonElement packet,long number,bool enabled)
    {
        long sent=awaiting;
        awaiting=0;
        if(sent>0&&enabled&&number-1==sent&&
           packet.TryGetProperty("acceptedReply",out var value)&&value.ValueKind==JsonValueKind.Number&&
           value.TryGetInt64(out var received)&&received==sent)
            Answered();
    }

    internal void SourceChanged()
    {
        // A confirmed prior session may still be reopened, but pending
        // selections and answers cannot be combined across lifetimes.
        awaiting=0;
        selected=null;
        answered=false;
    }

    internal void Answered()
    {
        if(answered||ambiguous)return;
        answered=true;
        SaveIfReady();
    }

    private void Clear()
    {
        if(Previous==null)return;
        var older=Previous;
        Previous=null;
        try
        {
            CheckPath(file);
            if(Read()==older)File.Delete(file);
        }
        catch(Exception ex)when(Optional(ex)){}
    }

    private void SaveIfReady()
    {
        if(!answered||selected==null||Previous==selected||ambiguous)return;
        string? temporary=null;
        try
        {
            CheckPath(file);
            var dir=Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(dir);
            CheckPath(file);
            byte[] plain=JsonSerializer.SerializeToUtf8Bytes(selected.Setting());
            byte[] bytes;
            try{bytes=ProtectedData.Protect(plain,scope,DataProtectionScope.CurrentUser);}
            finally{CryptographicOperations.ZeroMemory(plain);}
            string draft=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
            using(var output=new FileStream(draft,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                temporary=draft;
                output.Write(bytes);
            }
            File.Move(draft,file,true);
            temporary=null;
            Previous=selected;
        }
        catch(Exception ex)when(Optional(ex)){}
        finally
        {
            if(temporary!=null)
                try{CheckPath(temporary);File.Delete(temporary);}
                catch(Exception ex)when(Optional(ex)){}
        }
    }
}
