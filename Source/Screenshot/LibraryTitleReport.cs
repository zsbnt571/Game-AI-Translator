using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal enum TitleProblem { MissingProfile, Empty, Format, TooLong, NoChinese, Validation, Timeout, Service }

// Only local card labels and typed reasons belong in this view. Do not keep
// provider output, request parameters or exception messages in the history.
internal sealed class LibraryTitleReport
{
    private sealed record Item(string Id,string Title,ApplicationLanguage Language,TitleProblem Reason);
    private readonly List<Item> problems=[];
    private ApplicationLanguage? lastLanguage;
    private string? summary;
    internal event Action? Changed;
    private void Invalidate(){summary=null;Changed?.Invoke();}

    internal void Set(RecentGame game,ApplicationLanguage language,TitleProblem? reason)
    {
        int index=problems.FindIndex(x=>x.Id==game.Id&&x.Language==language);
        if(reason==null)
        {
            if(index>=0){problems.RemoveAt(index);Invalidate();}
            return;
        }
        var item=new Item(game.Id,game.Name,language,reason.Value);
        if(index>=0)
        {
            if(problems[index]==item)return;
            problems.RemoveAt(index);
        }
        problems.Insert(0,item);
        if(problems.Count>64)problems.RemoveAt(problems.Count-1);
        Invalidate();
    }

    internal void Retain(IReadOnlySet<string> current)
    {
        if(problems.RemoveAll(row=>!current.Contains(row.Id))!=0)Invalidate();
    }

    internal static string Message(TitleProblem reason)=>reason switch
    {
        TitleProblem.MissingProfile=>UiLanguage.Text("请先配置此游戏的翻译方案。"),
        TitleProblem.Empty=>UiLanguage.Text("没有收到译名。"),
        TitleProblem.Format=>UiLanguage.Text("回复中没有可用的单个标题。"),
        TitleProblem.TooLong=>UiLanguage.Text("译名超过 120 个字符。"),
        TitleProblem.NoChinese=>UiLanguage.Text("译名中没有汉字。"),
        TitleProblem.Validation=>UiLanguage.Text("译文未通过原文校验。"),
        TitleProblem.Timeout=>UiLanguage.Text("翻译请求超时。"),
        _=>UiLanguage.Text("翻译请求失败")
    };
    internal string Summary(ApplicationLanguage language)
    {
        if(lastLanguage==language&&summary!=null)return summary;
        var rows=problems.Where(row=>row.Language==language).ToArray();
        lastLanguage=language;
        if(rows.Length==0)return summary="";
        var heading=UiLanguage.FormatTemplate("最近未补齐的译名（{0}）",rows.Length);
        return summary=heading+Environment.NewLine+string.Join(Environment.NewLine,
            rows.Select(row=>row.Title+"  ·  "+Message(row.Reason)));
    }
}

internal static partial class LibraryNameTranslation
{
    private const string ReasonKey="Fusion.TitleProblem";
    internal static TitleProblem Problem(Exception ex)=>ex.Data[ReasonKey] is TitleProblem reason?reason:
        ex is ProviderEmptyTranslationException?TitleProblem.Empty:
        ex is TimeoutException or OperationCanceledException?TitleProblem.Timeout:TitleProblem.Service;

    internal static InvalidDataException Invalid(TitleProblem reason)
    {
        var error=new InvalidDataException(LibraryTitleReport.Message(reason));
        error.Data[ReasonKey]=reason;
        return error;
    }

    // Accept a single unambiguous value without a second paid request.
    // Never pick an arbitrary first line from alternatives or explanations.
    internal static string Validate(string text,ApplicationLanguage? language=null)
    {
        string value=text.Trim();
        if(value.Length>4096)throw Invalid(TitleProblem.TooLong);
        const string fence="```";
        if(value.StartsWith(fence,StringComparison.Ordinal))
        {
            int line=value.IndexOf('\n');
            if(line<3||line>=value.Length-3||!value.EndsWith(fence,StringComparison.Ordinal)||
                value[3..line].Trim().ToLowerInvariant() is not ("" or "text" or "plaintext" or "json"))
                throw Invalid(TitleProblem.Format);
            value=value[(line+1)..^3].Trim();
        }
        // Bracketed edition labels are valid, arrays of candidates are not.
        var afterBracket=value.StartsWith('[')?value.AsSpan(1).TrimStart():default;
        if(value.StartsWith('{')||afterBracket is ['"' or '{' or '[',..]||
            value.StartsWith('"')&&value.EndsWith('"'))
        {
            try
            {
                using var doc=JsonDocument.Parse(value,new JsonDocumentOptions{MaxDepth=3});
                var root=doc.RootElement;
                if(root.ValueKind==JsonValueKind.Object)
                {
                    var fields=root.EnumerateObject().Take(2).ToArray();
                    if(fields.Length!=1||fields[0].Name.ToLowerInvariant() is not ("title" or "translation" or "translatedtitle" or "translated_title"))
                        throw Invalid(TitleProblem.Format);
                    root=fields[0].Value;
                }
                if(root.ValueKind!=JsonValueKind.String)throw Invalid(TitleProblem.Format);
                value=root.GetString()!.Trim();
            }
            catch(JsonException){throw Invalid(TitleProblem.Format);}
        }
        if(value.Length>=2&&value[0]=='“'&&value[^1]=='”')value=value[1..^1].Trim();
        if(value.Length==0)throw Invalid(TitleProblem.Empty);
        if(value.Length>120)throw Invalid(TitleProblem.TooLong);
        if(value.Any(c=>char.IsControl(c)||c is '\u2028' or '\u2029')||value.Contains(fence,StringComparison.Ordinal)
            ||!Regex.IsMatch(value,@"\p{L}"))throw Invalid(TitleProblem.Format);
        if((language??UiLanguage.Current)==ApplicationLanguage.SimplifiedChinese&&!Regex.IsMatch(value,@"\p{IsCJKUnifiedIdeographs}"))
            throw Invalid(TitleProblem.NoChinese);
        return value;
    }
}
