using System.Text;

namespace ScreenshotTranslationUiTester;

internal static class AtomicDataRead
{
    // Small user documents can be shown from the last successful read during a replace.
    // A writer must revalidate a borrowed snapshot before using it for an update.
    private sealed class Snapshot
    {
        internal string? Value;
        internal bool Borrowed;
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Snapshot> snapshots=new(StringComparer.OrdinalIgnoreCase);
    internal static string SnapshotText(string path)
    {
        var state=snapshots.GetOrAdd(Path.GetFullPath(path),_=>new());
        lock(state)
        {
            try
            {
                var text=Text(path);
                state.Value=text;state.Borrowed=false;
                return text;
            }
            catch(IOException e) when(state.Value!=null && e is not (FileNotFoundException or DirectoryNotFoundException))
            {state.Borrowed=true;return state.Value;}
        }
    }
    internal static void VerifyWritable(string path)
    {
        if(!snapshots.TryGetValue(Path.GetFullPath(path),out var state))return;
        lock(state)
        {
            if(!state.Borrowed)return;
            if(!string.Equals(Text(path),state.Value,StringComparison.Ordinal))
                throw new IOException("文件已有更新，请刷新后再保存。");
            state.Borrowed=false;
        }
    }
    internal static T Read<T>(string path,Func<Stream,T> read)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                return read(stream);
            }
            catch(IOException) when(attempt<3){Thread.Sleep(12<<attempt);}
        }
    }
    internal static string Text(string path)=>Read(path,stream=>
    {
        using var reader=new StreamReader(stream,Encoding.UTF8,true);
        return reader.ReadToEnd();
    });
}
internal sealed class GameLibraryReadException(Exception cause):IOException(UiLanguage.Text("无法读取游戏库。"),cause);
