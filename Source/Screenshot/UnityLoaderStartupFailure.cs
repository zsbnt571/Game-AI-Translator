using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal enum LoaderIssue { General, Encoding, Missing, Architecture, Interface, Permission, Runtime }

// Do not show raw preloader messages, third-party paths or service tokens.
internal sealed class UnityLoaderStartupException(LoaderIssue issue,string name) : IOException(Explain(issue)+"\n"+name)
{
    internal string LogName {get;}=name;
    internal LoaderIssue Issue {get;}=issue;
    internal static string Explain(LoaderIssue issue)=>UiLanguage.Text(issue switch
    {
        LoaderIssue.Encoding=>"Unity 加载器遇到路径编码问题。请检查游戏和临时目录的路径。",
        LoaderIssue.Missing=>"Unity 加载器找不到所需组件。请核对日志中的依赖文件和加载器版本。",
        LoaderIssue.Architecture=>"Unity 加载器无法加载二进制组件。请检查游戏和组件的位数及文件完整性。",
        LoaderIssue.Interface=>"Unity 加载器接口不兼容。请核对加载器和现有插件的版本。",
        LoaderIssue.Permission=>"Unity 加载器访问文件时被拒绝。请检查日志中对应文件的访问权限。",
        LoaderIssue.Runtime=>"Unity 加载器无法初始化运行环境。请检查运行库及加载器版本。",
        _=>"Unity 加载器初始化失败，翻译组件尚未启动。请查看本次加载日志。"
    });
}

// Only this launch's new evidence counts. A changed timestamp alone is not an error.
// Appended reports can contain a previous launch. Parse only the new suffix.
internal sealed class UnityLoaderStartupFailure
{
    private readonly string root;
    private readonly Dictionary<string,Stamp> before=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,byte[]> originalContent=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Stamp> scanned=new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTime started=DateTime.UtcNow;
    private readonly record struct Stamp(long Length,long Written,long Created);
    private static Stamp State(FileInfo f)=>new(f.Length,f.LastWriteTimeUtc.Ticks,f.CreationTimeUtc.Ticks);
    internal UnityLoaderStartupFailure(string exe)
    {
        root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        foreach(var f in Files())
            try
            {
                var stamp=State(f);
                before[f.Name]=stamp;
                if(stamp.Length>0&&stamp.Length<=512*1024)
                {
                    using var input=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    originalContent[f.Name]=Digest(input,stamp.Length);
                }
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }
    private static byte[] Digest(Stream input,long count)
    {
        var bytes=new byte[(int)count];
        input.ReadExactly(bytes);
        return System.Security.Cryptography.SHA256.HashData(bytes);
    }
    private IEnumerable<FileInfo> Files()
    {
        try
        {
            UnityMonoLaunchPath.RequirePlainParents(root);
            return new DirectoryInfo(root).EnumerateFiles("preloader_*.log",new EnumerationOptions{
                RecurseSubdirectories=false,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint})
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(64).ToArray();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return [];}
    }
    internal static LoaderIssue? Classify(string text)
    {
        if(!text.Contains("Exception",StringComparison.Ordinal)||!text.Contains("BepInEx",StringComparison.Ordinal))return null;
        if(!text.Contains("Doorstop.Entrypoint.Start",StringComparison.Ordinal)&&
           !(text.Contains("Could not run preloader!",StringComparison.Ordinal)&&
            (text.Contains("BepInEx.Unity.Mono.Preloader",StringComparison.Ordinal)||
             text.Contains("BepInEx.Unity.IL2CPP.Preloader",StringComparison.Ordinal)||
             text.Contains("BepInEx.Preloader.Preloader",StringComparison.Ordinal))))return null;
        bool Has(string marker)=>text.Contains(marker,StringComparison.OrdinalIgnoreCase);
        if(Has("Illegal byte sequence")||Has("StackTraceFixes.OnILChainRefresh")||Has("DecoderFallbackException"))
            return LoaderIssue.Encoding;
        if(Has("UnauthorizedAccessException")||Has("Access to the path")&&Has("denied"))return LoaderIssue.Permission;
        if(Has("BadImageFormatException")||Has("incorrect format"))return LoaderIssue.Architecture;
        if(Has("FileNotFoundException")||Has("DllNotFoundException")||Has("DirectoryNotFoundException"))return LoaderIssue.Missing;
        if(Has("MissingMethodException")||Has("MissingFieldException")||Has("TypeLoadException")||Has("EntryPointNotFoundException"))
            return LoaderIssue.Interface;
        if(Has("hostfxr")||Has("coreclr")||Has("runtimeconfig.json"))return LoaderIssue.Runtime;
        return LoaderIssue.General;
    }

    internal UnityLoaderStartupException? ReadIssue()
    {
        foreach(var file in Files().Take(8))
        {
            try
            {
                var state=State(file);
                if(state.Length<=0||scanned.GetValueOrDefault(file.Name)==state)continue;
                bool existed=before.TryGetValue(file.Name,out var old);
                if(existed&&old==state||!existed&&file.LastWriteTimeUtc<started.AddSeconds(-2))continue;
                UnityMonoLaunchPath.RequirePlainParents(root);
                if(File.GetAttributes(file.FullName).HasFlag(FileAttributes.ReparsePoint))continue;
                using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                if(stream.Length!=state.Length)continue;
                if(existed&&state.Created==old.Created&&state.Length>=old.Length)
                {
                    bool appended=!originalContent.TryGetValue(file.Name,out var previous)||
                        Digest(stream,old.Length).AsSpan().SequenceEqual(previous);
                    if(appended&&state.Length==old.Length){scanned[file.Name]=state;continue;}
                    stream.Position=appended?old.Length:0;
                }
                const int max=512*1024;
                if(stream.Length-stream.Position>max)stream.Position=stream.Length-max;
                using var reader=new StreamReader(stream,Encoding.UTF8,true);
                var buffer=new char[(int)(stream.Length-stream.Position)+1];
                int length=reader.ReadBlock(buffer,0,buffer.Length);
                file.Refresh();
                if(!file.Exists||State(file)!=state||length>=buffer.Length)continue;
                scanned[file.Name]=state;
                if(Classify(new(buffer,0,length)) is {} issue)
                {
                    string name=Regex.IsMatch(file.Name,@"\Apreloader_[0-9_-]{1,64}\.log\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
                        ?file.Name:"preloader_*.log";
                    return new(issue,name);
                }
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        }
        return null;
    }
    internal string? Read()=>ReadIssue()?.Message;
}
