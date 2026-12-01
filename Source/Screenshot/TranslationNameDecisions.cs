using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class TranslationNameDecisions
{
    internal const string ConflictCode="term-rule-conflict";
    internal sealed record Decision(string Rule,string Value,string Evidence);
    internal static string Evidence(string key,TranslationWorkspaceStore.Document doc,IEnumerable<string> sources)
    {
        // Machine translations, glossary revisions and timestamps are not independent evidence.
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string s){hash.AppendData(Encoding.UTF8.GetBytes(s));hash.AppendData([0]);}
        Add(doc.NameKinds.GetValueOrDefault(key)??"");
        foreach(var s in sources.Where(s=>TranslationGlossary.Contains(s,key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))Add(s);
        foreach(var p in doc.Manual.Where(p=>TranslationGlossary.Contains(p.Key,key)).OrderBy(p=>p.Key,StringComparer.Ordinal)){Add(p.Key);Add(p.Value);}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static bool AutomaticLine(TranslationReviewHistory.Entry entry)=>!entry.Action.StartsWith("撤销",StringComparison.Ordinal)
        &&new[]{"统一","术语类型","复合名称"}.Any(entry.Action.Contains)&&!entry.Action.Contains("修改统一译名");
    internal static Dictionary<string,string> HistoricalConflicts(TranslationWorkspaceStore.Document doc,TranslationReviewHistory.Entry[] history)
    {
        var decisions=new Dictionary<string,(string Value,string Rule,string Old)>(StringComparer.Ordinal);
        var conflicts=new Dictionary<string,string>(StringComparer.Ordinal);
        static string Fold(string v)=>Regex.Replace(v,@"[\s\p{P}的]","").ToUpperInvariant();
        void Observe(string key,string? old,string? next,string rule){
            if(old==null||next==null||next==old||!doc.Terms.ContainsKey(key)||doc.TermRules.GetValueOrDefault(key)?.Origin!="automatic")return;
            if(decisions.TryGetValue(key,out var prior)&&prior.Rule!=rule&&prior.Value==old && Fold(next)==Fold(prior.Old))
                conflicts[key]=$"自动规则给出不同译名「{old}」和「{next}」，当前保留「{doc.Terms[key]}」。";
            decisions[key]=(next,rule,old);
        }
        foreach(var h in history.OrderBy(v=>v.At)){
            if(AutomaticLine(h))foreach(var l in h.Lines)Observe(l.Source,l.Before,l.After,h.Action);
            if(h.NamesAfter!=null)foreach(var (key,v) in h.NamesAfter){
                var old=h.NamesBefore?.GetValueOrDefault(key);
                if(old?.Origin=="automatic"&&v.Origin=="automatic")Observe(key,old.Text,v.Text,h.Action);
            }
        }
        return conflicts;
    }
    internal static string? Objection(string key,string next,string rule,string evidence,TranslationWorkspaceStore.Document doc,TranslationReviewHistory.Entry[] history)
    {
        var current=doc.Terms.GetValueOrDefault(key);
        if(current==null||current==next)return null;
        if(doc.NameDecisions.TryGetValue(key,out var saved)&&saved.Value==current){
            if(saved.Rule!=rule||saved.Evidence==evidence)return $"「{saved.Rule}」保存了「{current}」；「{rule}」建议「{next}」。";
            return null;
        }
        var last=history.OrderByDescending(h=>h.At).FirstOrDefault(h=>
            h.NamesAfter?.GetValueOrDefault(key)?.Text==current&&h.NamesBefore?.GetValueOrDefault(key)?.Text is {} old&&old!=current ||
            AutomaticLine(h)&&h.Lines.Any(l=>l.Source==key&&l.After==current&&l.Before!=current));
        return last==null?null:$"已有自动规则「{last.Action}」采用「{current}」，新建议「{next}」需要核对。";
    }
    internal static string[] IsolatedSpellings(TranslationWorkspaceStore.Document doc,TranslationReviewHistory.Entry[] history,string key)
    {
        var forms=TranslationGlossary.Inflections(key).Prepend(key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return history.SelectMany(h=>forms.SelectMany(f=>new[]{h.NamesBefore?.GetValueOrDefault(f)?.Text,h.NamesAfter?.GetValueOrDefault(f)?.Text})
            .Concat(h.Lines.Where(l=>forms.Contains(l.Source)).SelectMany(l=>new[]{l.Before,l.After})))
            .Concat(forms.Select(f=>doc.Terms.GetValueOrDefault(f))).Where(s=>!string.IsNullOrWhiteSpace(s)).Select(s=>s!).Distinct(StringComparer.Ordinal).ToArray();
    }
    internal static bool WrapsName(string proposed,string chosen,IEnumerable<string> verified)=>
        !verified.Contains(proposed,StringComparer.Ordinal)&&verified.Any(v=>v.Length>=2&&v!=chosen&&v!=proposed&&proposed.Contains(v,StringComparison.Ordinal));
}
