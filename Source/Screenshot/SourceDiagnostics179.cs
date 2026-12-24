using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Observations explain capture; they never authorize a write, enter a translation
// cache, or infer that a translated value has appeared on screen.
internal sealed record SourceObservation(string Source,string Path,string Class,string Namespace,string Key,
    string IdentitySource,string Kind,string Culture,string CultureEvidence,string Stage,string Provenance,
    bool EmbeddedEligible,string HostStage="unknown",string ParentClass="",string ReadOnlyReason="",string VisibleSpeaker="");
internal sealed record SourceDiagnosticSnapshot(DateTimeOffset SampledAt,int Epoch,bool Supported,bool Partial,
    SourceObservation[] Entries,IReadOnlyDictionary<string,int> CaptureCounts);

internal static class SourceDiagnostics179
{
    internal const string Contract="fusion-ue-observations-1";
    internal const string Title="来源与漏词";
    internal const string Scope="仅显示最近一轮已观察文字，不代表整页或整个游戏。未取到的文字无法自动定位，请结合当时画面。";
    internal const string PrivateNotice="本页含游戏文字和资源位置，仅本机查看；导出状态报告只含分类计数。";
    internal const string SearchHint="搜索文字、控件或资源路径";
    internal const string Unsupported="此接入尚未提供逐条取词诊断；资源索引仍可查看。";
    internal const string NoIndex="当前方案暂无来源索引。读取文本后可查看；旧索引缺失的证据不会自动补造。";
    internal const string IndexFailed="来源索引暂时无法读取或超过查看限制；现有译文不受影响。";
    internal const string Limited="每类最多显示100项匹配结果，请缩小搜索范围。";
    internal const string CapabilityScope="引擎识别、资源候选、实时取词、译文回填是四个独立阶段。Slate 取到文字或找到本地化候选，不代表当前控件支持写回；写回仍需当前内容校验、控件归属验证和回读。";
    private static readonly string[] Stages=["native-slate-display-source","protected-display","live-widget-source","identity-unavailable","identity-query-unavailable","translated-source-still-visible","captured-awaiting-translation"];
    private static readonly string[] Provenances=["blueprintLocalizedCandidate","nativeLocalizedCandidate"];
    internal static string Field(JsonElement row,string name,int limit=4096)
        =>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String&&v.GetString() is {} s&&s.Length<=limit&&!s.Contains('\0')?s:"";
    private static bool Flag(JsonElement row,string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.True;
    internal static SourceDiagnosticSnapshot Read(JsonElement poll,int epoch)
    {
        bool supported=Field(poll,"textDiagnosticContract",64)==Contract;
        var rows=new List<SourceObservation>();var counts=new Dictionary<string,int>(StringComparer.Ordinal);bool partial=false;
        if(supported&&poll.TryGetProperty("textDiagnostics",out var input)&&input.ValueKind==JsonValueKind.Array)
        {
            int bytes=0,examined=0;
            foreach(var row in input.EnumerateArray())
            {
                if(++examined>128){partial=true;break;}
                string source=Field(row,"source",6000);if(string.IsNullOrWhiteSpace(source))continue;
                string path=Field(row,"path"),cls=Field(row,"class",120),ns=Field(row,"ns",512),key=Field(row,"key",512),identity=Field(row,"identitySource",6000);
                string speaker=cls=="RichTextBlock"?Field(row,"visibleSpeaker",80):"";
                if(speaker.Any(char.IsControl))speaker="";
                int size=Encoding.UTF8.GetByteCount(source+path+cls+ns+key+identity+speaker);
                if(bytes+size>262144){partial=true;break;}bytes+=size;
                string stage=Field(row,"stage",64);if(!Stages.Contains(stage,StringComparer.Ordinal))stage="unknown";
                string kind=Field(row,"sourceKind",64);if(kind!="umg-visible")kind=cls=="SlateText"?"native-slate":"unknown";
                string culture=Field(row,"culture",32),proof=Field(row,"cultureEvidence",32);
                if(proof!="native-locmeta"||culture.Length==0||!culture.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')){culture="";proof="unknown";}
                string provenance=Field(row,"provenance",64);if(!Provenances.Contains(provenance,StringComparer.Ordinal))provenance="";
                rows.Add(new(source,path,cls,ns,key,identity,kind,culture,proof,stage,provenance,Flag(row,"embeddedEligible"),
                    ParentClass:Field(row,"parentClass",120),ReadOnlyReason:Field(row,"readOnlyReason",120),VisibleSpeaker:speaker));
            }
        }
        if(supported&&poll.TryGetProperty("runtime",out var runtime)&&runtime.ValueKind==JsonValueKind.Object)
        {
            foreach(string name in new[]{"snapshotChecks","snapshotInvalidated","unidentified","currentObserved"})
                if(runtime.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out int n)&&n>=0)counts[name]=n;
            partial|=Flag(runtime,"snapshotPartial");
        }
        return new(DateTimeOffset.Now,epoch,supported,partial,rows.ToArray(),counts);
    }
    internal static SourceDiagnosticSnapshot? WithHost(SourceDiagnosticSnapshot? value,Func<string,string> classify)
        =>value is null?null:value with{Entries=value.Entries.Select(row=>row with{HostStage=classify(row.Source)}).ToArray()};
    internal static object? Export(SourceDiagnosticSnapshot? value)=>value is null?null:new
    {
        value.SampledAt,value.Epoch,value.Supported,value.Partial,ObservedControls=value.Entries.Length,
        CaptureStages=value.Entries.GroupBy(r=>r.Stage).ToDictionary(g=>g.Key,g=>g.Count()),
        HostStages=value.Entries.GroupBy(r=>r.HostStage).ToDictionary(g=>g.Key,g=>g.Count()),
        Counts=value.CaptureCounts,Scope="latest-bounded-observation; not-full-screen-coverage; no-pixel-proof"
    };
    internal static string Label(string code)=>UiLanguage.Text(code switch
    {
        "native-slate-display-source"=>"原生控件显示来源",
        "protected-display"=>"已保护的显示文字",
        "live-widget-source"=>"实时文字来源（控件写回另行验证）",
        "identity-unavailable"=>"已取到文字，缺少文本身份",
        "identity-query-unavailable"=>"身份查询不可用",
        "translated-source-still-visible"=>"已有译文，原文仍可观察",
        "captured-awaiting-translation"=>"已捕获，等待处理",
        "non-text"=>"仅变量或控制符",
        "language-excluded"=>"源语言筛选排除",
        "failed"=>"翻译失败，可查看状态后重试",
        "active"=>"正在翻译",
        "ready"=>"译文已就绪，画面显示未确认",
        "queued"=>"等待翻译调度",
        "protected"=>"显示保护，不作为新原文",
        "unreal-blueprint-candidate" or "blueprintLocalizedCandidate"=>"蓝图候选（未验证）",
        "unreal-native-candidate" or "nativeLocalizedCandidate"=>"原生候选（未验证）",
        "unreal-serialized-ftext"=>"资源序列化文本（显示未验证）",
        "unreal-native-locres"=>"原生语言资源",
        "unreal-source-unknown" or "catalog-position-unknown"=>"来源位置未确认",
        "umg-visible"=>"可见UMG控件",
        "native-slate"=>"原生Slate控件",
        "snapshotChecks"=>"累计控件检查",
        "snapshotInvalidated"=>"累计失效观察",
        "unidentified"=>"累计未识别身份",
        "currentObserved"=>"本轮观察文字",
        "benx-dialogue"=>"剧情对白字段（显示未验证）",
        "benx-choice"=>"剧情选项字段（显示未验证）",
        "benx-ui"=>"界面文字字段（显示未验证）",
        "benx-name"=>"角色名称字段（显示未验证）",
        "java-localization-json"=>"JAR 本地化字典（显示未验证）",
        "source-keyvalues"=>"Source 键值语言表（显示未验证）",
        "source-vccd"=>"Source 编译字幕（显示未验证）",
        _=>"未知"
    });
    internal static IEnumerable<string> Summary(SourceDiagnosticSnapshot? value)
    {
        if(value is null)yield break;
        yield return UiLanguage.Text(Title);yield return UiLanguage.Text(Scope);
        if(!value.Supported){yield return UiLanguage.Text(Unsupported);yield break;}
        yield return UiLanguage.Text("采样时间")+": "+value.SampledAt.ToString("HH:mm:ss");
        if(value.Partial)yield return UiLanguage.Text("本轮为限额采样，后续轮次继续检查其他控件。" );
        foreach(var g in value.Entries.GroupBy(r=>r.Stage))yield return Label(g.Key)+": "+g.Count();
        foreach(var g in value.Entries.GroupBy(r=>r.HostStage))yield return Label(g.Key)+": "+g.Count();
        foreach(var pair in value.CaptureCounts)yield return Label(pair.Key)+": "+pair.Value;
    }
    internal static string LocalText(SourceDiagnosticSnapshot? value,TranslationOriginIndex.Document? index,string query,string? indexError=null)
    {
        var b=new StringBuilder();void Line(string text="")=>b.AppendLine(text);
        void Pair(string label,string value)=>Line(UiLanguage.Text(label)+": "+(value.Length>0?value:UiLanguage.Text("未知")));
        bool Match(params string[] fields)=>query.Length==0||fields.Any(f=>f.Contains(query,StringComparison.OrdinalIgnoreCase));
        Line(UiLanguage.Text(PrivateNotice));Line(UiLanguage.Text(Scope));Line(UiLanguage.Text(Limited));
        if(value?.Supported==true||index?.Entries.Any(e=>e.Kind.StartsWith("unreal-",StringComparison.Ordinal))==true)Line(UiLanguage.Text(CapabilityScope));
        Line();
        Line(UiLanguage.Text("运行时观察"));
        if(value is null||!value.Supported)Line(UiLanguage.Text(Unsupported));
        else
        {
            foreach(string text in Summary(value).Skip(2))Line(text);
            var rows=value.Entries.Where(r=>Match(r.Source,r.Path,r.Namespace,r.Key,r.VisibleSpeaker)).Take(100);
            foreach(var row in rows)
            {
                Line();Pair("画面文字",row.Source);if(row.VisibleSpeaker.Length>0)Pair("角色",row.VisibleSpeaker);Pair("取词状态",Label(row.Stage));Pair("翻译状态",Label(row.HostStage));
                Pair("控件来源",Label(row.Kind));Pair("控件路径",row.Path);Pair("控件类型",row.Class);
                Pair("命名空间",row.Namespace);Pair("文本键",row.Key);Pair("身份原文",row.IdentitySource);
                Pair("资源语言",row.Culture);Pair("语言证据",row.CultureEvidence=="native-locmeta"?".locmeta":"");
                if(row.Provenance.Length>0)Pair("来源等级",Label(row.Provenance));
                Pair("控件回填状态",UiLanguage.Text(row.EmbeddedEligible?"桥接器报告可尝试回填，画面结果仍未确认":"当前仅有取词证据，未授予此控件回填权限"));
            }
        }
        Line();Line(UiLanguage.Text("资源来源索引"));
        if(index is null){Line(UiLanguage.Text(indexError??NoIndex));return b.ToString();}
        Pair("索引时间",index.ScannedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        Pair("索引条目",index.Entries.Length.ToString());
        Line(UiLanguage.Text("资源候选不证明当前画面出现，也不授予写回权限。"));
        if(!index.ReadCompleted||index.OriginsTruncated)Line(UiLanguage.Text("索引未完整读取或已截断。"));
        foreach(var row in index.Entries.Where(r=>Match(r.Source,r.File,r.Location)).Take(100))
        {
            Line();Pair("原文",row.Source);Pair("来源等级",row.Kind.StartsWith("unreal-",StringComparison.Ordinal)||row.Kind.StartsWith("benx-",StringComparison.Ordinal)||row.Kind is "catalog-position-unknown" or "java-localization-json" or "source-keyvalues" or "source-vccd"?Label(row.Kind):row.Kind);
            Pair("资源文件",row.File);Pair("资源位置",row.Location);Pair("文件SHA256",row.FileHash);Pair("原文SHA256",row.SourceHash);Pair("资源语言",row.Language);
            if(row.Context.StartsWith('{'))try
            {
                using var context=JsonDocument.Parse(row.Context);
                Pair("命名空间",Field(context.RootElement,"ns",512));Pair("文本键",Field(context.RootElement,"key",512));
            }catch(JsonException){}
        }
        return b.ToString();
    }
    internal static (TranslationOriginIndex.Document? Index,string? Error) LoadIndex(string? path)
    {
        try
        {
            if(path is null||!File.Exists(path))return (null,null);
            if(new FileInfo(path).Length>32*1024*1024)return (null,IndexFailed);
            using var file=File.OpenRead(path);var index=JsonSerializer.Deserialize<TranslationOriginIndex.Document>(file);
            return index is {Version:1,Entries:not null}&&index.Entries.Length<=100000&&index.Entries.All(r=>r is not null&&r.Source is not null&&r.File is not null&&r.Location is not null&&r.Kind is not null&&r.Context is not null&&r.FileHash is not null&&r.SourceHash is not null&&r.Language is not null)?(index,null):(null,IndexFailed);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException){return (null,IndexFailed);}
    }
}
