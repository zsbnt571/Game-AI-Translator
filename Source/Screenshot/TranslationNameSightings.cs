namespace ScreenshotTranslationUiTester;

// A visit starts when the authored current page changes. Repeated bridge polls do not count.
internal sealed class TranslationNameSightings
{
    internal sealed record Row(string Name,string Source,string ModelText,int Count);
    private readonly Dictionary<(string,string,string),int> delta=new();
    private readonly Dictionary<string,(string[] Names,int Visits)> pending=new(StringComparer.Ordinal);
    private string current="";
    internal void Enter(string source,TranslationWorkspaceStore.Document doc,Func<string,string?> known)
    {
        if(current==source)return;
        current=source;
        if(source.Length==0)return;
        var names=TranslationGlossary.Applicable(doc.Terms,[source]).Keys.Where(key=>doc.NameKinds.ContainsKey(key)||doc.TermRules.GetValueOrDefault(key)?.Scope=="entity").ToArray();
        if(names.Length==0)return;
        if(known(source) is {Length:>0} text){Add(names,source,text,1);return;}
        pending[source]=(names,pending.GetValueOrDefault(source).Visits+1);
    }
    internal void Answer(string source,string text)
    {
        if(pending.Remove(source,out var visit))Add(visit.Names,source,text,visit.Visits);
    }
    private void Add(string[] names,string source,string text,int visits)
    {
        foreach(string name in names){
            var key=(name,source,text);
            delta[key]=delta.GetValueOrDefault(key)+visits;
        }
    }
    internal void Review(IEnumerable<string> names,string source,string text)
    {
        foreach(var name in names)delta.TryAdd((name,source,text),0);
    }
    internal static Row[] Read(TranslationWorkspaceStore store)=>
        CatalogPersistence182.Read<Row[]>(store.FilePath+".name-sightings.json")??[];
    internal void Flush(TranslationWorkspaceStore store)
    {
        if(delta.Count==0)return;
        string path=store.FilePath+".name-sightings.json";
        using var mutex=new Mutex(false,@"Local\Fusion.NameSightings."+TranslationNameBody.Key("",path.ToUpperInvariant(),""));
        try{mutex.WaitOne();}catch(AbandonedMutexException){}
        try
        {
            var all=Read(store).ToDictionary(r=>(r.Name,r.Source,r.ModelText),r=>r.Count);
            foreach(var pair in delta)all[pair.Key]=all.GetValueOrDefault(pair.Key)+pair.Value;
            TranslationStorage.WriteJson(path,all.Select(p=>new Row(p.Key.Name,p.Key.Source,p.Key.ModelText,p.Value)).ToArray());
            delta.Clear();
        }
        finally{mutex.ReleaseMutex();}
    }
}
