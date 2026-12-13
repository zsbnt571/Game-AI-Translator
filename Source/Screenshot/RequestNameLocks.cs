using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// These markers affect the spelling of names, never the integrity of engine markup.
internal sealed class RequestNameLocks
{
    internal sealed record Slot(string Source,string Target,string Token);
    internal List<Slot> Slots {get;}=[];
    private readonly string prefix;
    private readonly string locale;
    internal RequestNameLocks(string source,string targetLanguage)
    {
        prefix="⟦NAME";
        while(source.Contains(prefix,StringComparison.Ordinal)) prefix+="X";
        locale=targetLanguage;
    }
    internal string Protect(string passage,IReadOnlyDictionary<string,string> terms,IReadOnlySet<string>? names)
    {
        var result=new StringBuilder();
        int position=0;
        foreach(var hit in FreeGlossaryMatches.Find(passage,terms,includeAutomatic:true))
        {
            string key=passage.Substring(hit.Start,hit.Length);
            if(!terms.TryGetValue(key,out string? target) || target!=hit.Target ||
                !(names?.Contains(key)==true || TranslationGlossary.Rules(terms).GetValueOrDefault(key)?.Scope=="entity")) continue;
            string marker=prefix+Slots.Count+"⟧";
            result.Append(passage,position,hit.Start-position).Append(marker);
            Slots.Add(new(key,target,marker));
            position=hit.Start+hit.Length;
        }
        return position==0?passage:result.Append(passage,position,passage.Length-position).ToString();
    }
    internal string Restore(string text,out string[] review)
    {
        var marked=new HashSet<string>(StringComparer.Ordinal);
        var seen=new HashSet<int>();
        int last=-1;
        string restored=Regex.Replace(text,Regex.Escape(prefix)+@"(\d+)(?:\|([^⟦⟧\r\n]{1,100}))?⟧",m=>{
            if(!int.TryParse(m.Groups[1].Value,out int index) || index>=Slots.Count)
            {foreach(var slot in Slots)marked.Add(slot.Source);return "";}
            var name=Slots[index];
            if(!seen.Add(index)||index<last)marked.Add(name.Source);
            last=index;
            string form=m.Groups[2].Value;
            if(form.Length==0 || form==name.Target)return name.Target;
            if(TargetNameGrammar.Language(locale)=="ru" && Regex.IsMatch(form,@"^[\p{L}\p{M}-]+$") &&
                TargetNameGrammar.CountInNewTranslation(form,name.Target,locale)==1)return form;
            marked.Add(name.Source);return name.Target;
        });
        for(int i=0;i<Slots.Count;i++)if(!seen.Contains(i))marked.Add(Slots[i].Source);
        if(TargetNameGrammar.Language(locale)=="ko")
            foreach(var name in Slots.Select(slot=>slot.Target).Distinct())
                restored=TargetNameGrammar.FixKoreanParticles(restored,Regex.Escape(name));
        review=marked.ToArray();
        return restored;
    }
}
