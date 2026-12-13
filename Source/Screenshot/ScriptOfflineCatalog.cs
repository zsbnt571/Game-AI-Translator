using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// These sources come from display statements and typed game resources. Selecting
// a source language admits one translation table in addition to shared fields.
internal sealed class ScriptOfflineCatalog
{
    private const int MaximumOrigins = 360000;
    private readonly List<CatalogTextOrigin> rows = [];
    private readonly List<CatalogReadIssue> issues = [];
    private readonly HashSet<string> inputFiles = new(StringComparer.Ordinal);
    private bool capped;
    private readonly List<NativeTableEntry> localizedEntries = [];
    internal void Localized(string locale, string key, string value)
    {
        if (string.IsNullOrEmpty(locale) || key.Length == 0 || value.Length > 6000) return;
        if (localizedEntries.Count >= MaximumOrigins)
        {
            if (!capped) Issue("", "已达到原文来源记录上限。");
            capped = true;
            return;
        }
        localizedEntries.Add(new(GameNativeLocalization.Locale(locale), key, value));
    }

    internal IEnumerable<CatalogTextOrigin> LanguageFiles() =>
        rows.Where(row => row.Language.Length > 0).DistinctBy(row => row.Language);
    internal void ReadFile(string name) => inputFiles.Add(name);

    internal void Issue(string path, string detail)
    {
        if (issues.Count < 128) issues.Add(new(CatalogIssueKind.Incomplete, path, detail));
    }

    internal void Add(string text, string file, string location, string digest, string kind, string locale = "",string[]? choicePrevious=null,string? choiceLocation=null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 6000 || text.Contains('\0') || GameResourcePath.IsColorLiteral(text) || GameResourcePath.IsProgram(text)) return;
        if (rows.Count >= MaximumOrigins)
        {
            if (!capped) Issue(file, "已达到原文来源记录上限。");
            capped = true;
            return;
        }
        rows.Add(new(text, file, location, digest, kind, "UTF-8", Language: locale){ChoicePrevious=choicePrevious,ChoiceLocation=choiceLocation});
    }

    internal RpgTextCatalogResult Finish(ApiSettings settings, bool originalFallback, string[]? additionalLanguages=null)
    {
        var languages = rows.Select(r => r.Language).Where(l => l.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        string requested = settings.CatalogLanguageHint ?? "";
        if(requested.Equals("native",StringComparison.OrdinalIgnoreCase)) requested="";
        else if (string.IsNullOrEmpty(requested))
            requested = UnityTextResourceLanguageSelection.RequestedLanguage(settings.SourceLanguage) ?? "";
        string selected = languages.FirstOrDefault(l => l.Equals(requested, StringComparison.OrdinalIgnoreCase)) ??
            languages.FirstOrDefault(l => requested.Length > 0 && l.Split('-')[0].Equals(requested.Split('-')[0], StringComparison.OrdinalIgnoreCase)) ?? "";
        if (selected.Length == 0 && requested.Length == 0 && !originalFallback)
            selected = languages.FirstOrDefault(l => l == "en") ?? languages.FirstOrDefault() ?? "";
        var extra=(additionalLanguages??[]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool includeShared = !originalFallback || selected.Length == 0;
        var origins = rows.Where(r => r.Language.Length == 0 ? includeShared : r.Language.Equals(selected, StringComparison.OrdinalIgnoreCase)||extra.Contains(r.Language.Split('-')[0])).ToArray();
        var texts = origins.Select(r => r.Text).Distinct(StringComparer.Ordinal).ToArray();
        var shared = origins.Where(r => r.Language.Length == 0).Select(r => r.Text).ToHashSet(StringComparer.Ordinal);
        var localized = origins.Where(r => r.Language.Length > 0).Select(r => r.Text).ToHashSet(StringComparer.Ordinal);
        bool complete = inputFiles.Count > 0 && issues.Count == 0;
        return new(texts, inputFiles.Count, issues.Select(i => i.Source + " · " + i.Reason).ToArray())
        {
            NativeTableEntries = localizedEntries.ToArray(), Origins = origins, TrustedSourceTexts = localized, UnlocalizedSourceTexts = shared,
            SelectedLanguage = selected, AvailableLanguages = languages, SkippedByLanguage = rows.Count - origins.Length,
            ReadCompleted = complete,
            Report = new(complete, issues.ToArray())
        };
    }

    internal static string Locale(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Equals("None",StringComparison.OrdinalIgnoreCase)) return "";
        string normalized = UnityTextResourceLanguageSelection.DeclaredLocale(name.Replace('_', '-'));
        return normalized == "und-declared" ? name.ToLowerInvariant().Replace('_','-') : normalized;
    }
}

internal static class RenpyOfflineCatalog
{
    internal static string SpeakerScope(string symbol,string source)=>GameCharacterBinding.Hash(symbol+"\\0"+source);
    internal const string Boundary = "读取 game 目录及 RPA 2/3 中的对白、选项与界面字面量，保留脚本和行号。运行时拼接的文字在游戏显示后处理。";

    internal static bool ScriptFile(string path)
    {
        string name=Path.GetFileName(path);
        return !name.StartsWith("zz_fusion_", StringComparison.OrdinalIgnoreCase) &&
            !name.StartsWith("zz-fusion-", StringComparison.OrdinalIgnoreCase) &&
            Path.GetExtension(name).ToLowerInvariant() is ".rpy" or ".rpyc" or ".rpym" or ".rpymc" or ".rpa";
    }
    internal static IEnumerable<string> Files(string root,CancellationToken token = default)
    {
        var next = new Stack<string>();next.Push(root);
        while(next.Count>0)
        {
            string dir=next.Pop();token.ThrowIfCancellationRequested();
            foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if((f.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                if(f is DirectoryInfo)
                {
                    if (f.Name.ToLowerInvariant() is not ("saves" or "cache" or "__pycache__")) next.Push(f.FullName);
                }
                else if(ScriptFile(f.Name))yield return f.FullName;
            }
        }
    }
    internal static OfflineTranslationCapability Inspect(string exe)
    {
        string root=Path.Combine(Path.GetDirectoryName(exe)!,"game");
        if(!Directory.Exists(root))return new(OfflineResourceState.Missing,root,"","找不到 Ren’Py 的 game 目录："+root);
        bool unknown=false;
        try
        {
            foreach(string file in Files(root))
            {
                string ext=Path.GetExtension(file).ToLowerInvariant();
                if(ext==".rpa")
                {
                    using var stream=File.OpenRead(file);var b=new byte[8];
                    if(stream.ReadAtLeast(b,8,false)!=8 || !(b.AsSpan().SequenceEqual("RPA-2.0 "u8)||b.AsSpan().SequenceEqual("RPA-3.0 "u8))){unknown=true;continue;}
                }
                return new(OfflineResourceState.Ready,root,"Ren’Py 脚本 / RPA",Boundary);
            }
            return new(unknown?OfflineResourceState.Unsupported:OfflineResourceState.Missing,root,"Ren’Py",
                unknown?"当前读取器支持 RPA 2/3。":"game 目录中未找到游戏脚本或 RPA 资源。");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return new(OfflineResourceState.Unavailable,root,"Ren’Py",e.Message);}
    }

    internal static RpgTextCatalogResult Read(GameInfo game, ApiSettings settings, CancellationToken token) =>
        Read(game,settings,token,out _);

    internal static RpgTextCatalogResult Read(GameInfo game, ApiSettings settings, CancellationToken token,out HashSet<string> dynamicActors)
    {
        string root = Path.Combine(Path.GetDirectoryName(game.ExePath)!, "game");
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("找不到 Ren’Py 的 game 目录：" + root);
        string python = Path.Combine(AppContext.BaseDirectory, "runtime", "python", "python.exe");
        if (!File.Exists(python)) throw new FileNotFoundException("缺少离线脚本读取组件。", python);
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RenpyOfflineCatalog.py")
            ?? throw new IOException(UiLanguage.Text("缺少 Ren’Py 原文读取器。"));
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "-I", "-S", "-B", "-X", "utf8", "-", root }) info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException(UiLanguage.Text("无法启动离线脚本读取器。"));
        using var stop = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var stderr = process.StandardError.ReadToEndAsync(token);
        var result = JsonDocument.ParseAsync(process.StandardOutput.BaseStream, cancellationToken: token);
        try
        {
            using var tables = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RenpyDataCandidates.py")
                ?? throw new IOException(UiLanguage.Text("缺少 Ren’Py 数据表读取器。"));
            tables.CopyTo(process.StandardInput.BaseStream);
            process.StandardInput.BaseStream.WriteByte((byte)'\n');
            resource.CopyTo(process.StandardInput.BaseStream);
            process.StandardInput.Close();
            process.WaitForExitAsync(token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException(UiLanguage.Text("读取 Ren’Py 脚本失败。")+" "+UiLanguage.Text(SafeDiagnosticOutput.Summary(stderr.GetAwaiter().GetResult())));
            using var parsed = result.GetAwaiter().GetResult();
            var catalog = new ScriptOfflineCatalog();
            string[] formatters=parsed.RootElement.GetProperty("formatters").Deserialize<string[]>()??[];
            if(CatalogScan182.Current?.ComparisonOnly!=true)RenpyTranslationText.SaveVerified(game.ExePath,formatters);
            foreach (var input in parsed.RootElement.GetProperty("inputs").EnumerateArray()) catalog.ReadFile(input.GetString()!);
            foreach (var r in parsed.RootElement.GetProperty("rows").EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                string kind = r[2].GetString()!;
                catalog.Add(r[3].GetString()!, r[0].GetString()!, $"line:{r[1].GetInt32()}/{kind}/{r[6].GetString()}",
                    r[5].GetString()!, "renpy-" + kind, ScriptOfflineCatalog.Locale(r[4].GetString()!),r.GetArrayLength()==9?r[7].Deserialize<string[]>():null,r.GetArrayLength()==9?r[8].GetString():null);
            }
            foreach (var issue in parsed.RootElement.GetProperty("issues").EnumerateArray())
                catalog.Issue(issue[0].GetString()!, ComponentDiagnostic.Reader(issue[1].GetString()!));
            var collected=catalog.Finish(settings, originalFallback:true, additionalLanguages:TranslationLanguagePolicy.Selected(settings));
            dynamicActors=(parsed.RootElement.GetProperty("dynamicCharacters").Deserialize<string[]>()??[])
                .Select(symbol=>"renpy:"+symbol).ToHashSet(StringComparer.Ordinal);
            var names=parsed.RootElement.GetProperty("characters").Deserialize<Dictionary<string,string>>()??new();
            var speakers=parsed.RootElement.GetProperty("speakers").Deserialize<Dictionary<string,string>>()??new();
            var bindings=new Dictionary<string,GameCharacterBinding>(StringComparer.Ordinal);
            foreach(string source in collected.Texts)
            {
                if(!speakers.TryGetValue(source,out var id)||!names.TryGetValue(id,out var label))continue;
                var binding=new GameCharacterBinding("renpy:"+id,label,SpeakerScope(id,source),CatalogOnly:true);
                if(binding.Valid())bindings[source]=binding;
            }
            var pairs=new List<NativeTableEntry>();
            foreach(var row in parsed.RootElement.GetProperty("native").EnumerateArray())
            {
                string lang=row[0].GetString()!;
                string locale=lang=="source"?lang:GameNativeLocalization.Locale(lang);
                pairs.Add(new(locale,row[1].GetString()!,row[2].GetString()!));
                if(lang!="source")GameNativeLocalization.Observe(game.ExePath,locale,row[3].GetString()!);
            }
            return collected with{NativeTableEntries=pairs.ToArray(),CharacterBindings=bindings,CharacterRoster=names.Where(p=>GameCharacterBinding.ValidId("renpy:"+p.Key)).ToDictionary(p=>"renpy:"+p.Key,p=>p.Value)};
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally
        {
            if (!process.HasExited) try { process.Kill(true); } catch (InvalidOperationException) { }
        }
    }
}
