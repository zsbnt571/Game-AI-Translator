using System.Runtime.CompilerServices;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed class AutomaticGlossaryRemovals
{
    private static readonly ConditionalWeakTable<TranslationWorkspaceStore.Document,AutomaticGlossaryRemovals> cache=new();
    private readonly List<Dictionary<string,string>> priorTerms=[];

    internal static AutomaticGlossaryRemovals For(TranslationWorkspaceStore store,TranslationWorkspaceStore.Document current)
        =>cache.GetValue(current,doc=>new(store,doc));

    private AutomaticGlossaryRemovals(TranslationWorkspaceStore store,TranslationWorkspaceStore.Document current)
    {
        if(current.RemovedNames.Count==0)return;
        TranslationReviewHistory.Entry[] history;
        try{history=TranslationReviewHistory.Read(store);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){return;}
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var prior=current;
        // Walk backwards across automatic removals only. A later edit to the
        // same name bars its older evidence. Unrelated edits remain in force.
        foreach(var change in history)
        {
            if(change.NamesBefore is null || change.NamesAfter is null)continue;
            var next=prior with {Terms=new(prior.Terms),TermRules=new(prior.TermRules),
                NameKinds=new(prior.NameKinds),RemovedNames=new(prior.RemovedNames)};
            bool added=false;
            foreach(var (key,old) in change.NamesBefore)
            {
                if(!seen.Add(key)||change.Action!="自动移除名称"||old.Origin!="automatic"||old.Text is null||
                    !change.NamesAfter.TryGetValue(key,out var after)||after.Text!=null||after.Removed!=old.Text||
                    current.Terms.ContainsKey(key)||current.RemovedNames.GetValueOrDefault(key)!=old.Text)continue;
                next.Terms[key]=old.Text;
                next.TermRules[key]=new(old.Scope??"entity",old.Origin);
                if(old.Kind!=null)next.NameKinds[key]=old.Kind;
                next.RemovedNames.Remove(key);
                added=true;
            }
            if(!added)continue;
            TranslationGlossary.Register(next.Terms,next.TermRules);
            TranslationGlossary.RegisterNames(next.Terms,next);
            priorTerms.Add(next.Terms);prior=next;
        }
    }

    internal bool Explains(string source,string stamp,TranslationWorkspaceStore.Document current)
        =>priorTerms.Count>0&&!current.Requests.ContainsKey(source)&&!current.Manual.ContainsKey(source)
          &&TranslationGlossary.Stamp(current.Terms,source)!=stamp
          &&priorTerms.Any(terms=>TranslationGlossary.Stamp(terms,source)==stamp);
}
