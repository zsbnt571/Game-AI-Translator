using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A proof belongs to one validator build, game, profile, glossary and exact pair.
// Missing, foreign, edited and pre-upgrade proofs all go through the ordinary validator.
internal sealed class RpgStartupChecks
{
    private readonly ApiSettings settings;
    private readonly IReadOnlyDictionary<string,string> terms;
    private readonly ConcurrentDictionary<(string Source,string Value),string> reasons=new();
    private sealed record Proof(string Reason,string GlossaryStamp,bool Visible);
    private sealed record TermDependency(string Text,TranslationGlossary.TermRule? Rule,string? NameKind,bool Removed);
    private sealed record SavedValidation(Dictionary<string,TermDependency> Terms,Dictionary<string,Proof> Entries);
    private readonly Dictionary<string,TermDependency> dependencies;
    private readonly IReadOnlyDictionary<string,string> manual,requests;
    private readonly string[] changedForms=[];
    private readonly ConcurrentDictionary<string,Proof> current=new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string,bool> visible=new(StringComparer.Ordinal);
    private readonly EmbeddedSourceLanguagePolicy languagePolicy;
    private readonly string visibleLocale;
    private readonly bool nativeTarget;
    private readonly ConcurrentDictionary<string,Proof> previous=new(StringComparer.Ordinal);
    private readonly string path;
    private readonly byte[] identity;
    private int changes,hits,proofCount;
    private string proofState="missing";
    private readonly byte[] workspacePolicy;
    private readonly System.Diagnostics.Stopwatch timer=System.Diagnostics.Stopwatch.StartNew();
    private long last;
    internal RpgStartupChecks(string exe,ApiSettings settings,TranslationWorkspaceStore.Document document,EmbeddedSourceLanguagePolicy languagePolicy)
    {
        this.languagePolicy=languagePolicy;visibleLocale=languagePolicy.Tracker.Locale;nativeTarget=languagePolicy.NativeTargetVisible;
        this.settings=settings;terms=document.Terms;
        manual=document.Manual;requests=document.Requests;
        dependencies=document.Terms.Keys.Concat(document.RemovedNames.Keys).Distinct(StringComparer.Ordinal)
            .ToDictionary(key=>key,key=>new TermDependency(document.Terms.GetValueOrDefault(key)??"",
                document.TermRules.GetValueOrDefault(key),document.NameKinds.GetValueOrDefault(key),document.RemovedNames.ContainsKey(key)),StringComparer.Ordinal);
        workspacePolicy=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document));
        string profile=RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl));
        path=Path.Combine(TranslationRoute.DataRoot(exe),"rpg-startup-validation",profile+".proof");
        var content=TranslationContentSettings.From(settings);
        // Dispatch size does not change the validity of an existing translation.
        content.OfflineBatchSize=content.BackgroundBatchSize=0;
        var policy=new { Content=content,settings.TranslationEditionId,
            settings.RequestKind,settings.RequestTerms,Names=settings.RequestNames?.Order(StringComparer.Ordinal).ToArray() };
        string brands=Path.Combine(AppDataPaths.Root,"translation-brand-names.json");
        identity=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
            build=typeof(RpgStartupChecks).Module.ModuleVersionId,game=Path.GetFullPath(exe),policy,document.OriginalPeople,document.ManualSourceLocale,visibleLocale,nativeTarget,
            brandFile=BrandIdentity(brands),
            culture=System.Globalization.CultureInfo.CurrentCulture.Name}));
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>24*1024*1024)return;
            using var input=File.OpenRead(path);using var binary=new BinaryReader(input);
            if(!binary.ReadBytes(identity.Length).AsSpan().SequenceEqual(identity)){proofState="policy-changed";return;}
            proofState="invalid";
            int proofSize=binary.ReadInt32();if(proofSize<1||proofSize>4096)return;
            byte[] signature=binary.ReadBytes(proofSize),payload=binary.ReadBytes((int)(input.Length-input.Position));
            var digest=ProtectedData.Unprotect(signature,identity,DataProtectionScope.CurrentUser);
            if(!CryptographicOperations.FixedTimeEquals(digest,SHA256.HashData(payload)))return;
            var saved=JsonSerializer.Deserialize<SavedValidation>(payload);
            if(saved?.Entries is null||saved.Terms is null||saved.Entries.Count>150000)return;
            changedForms=dependencies.Keys.Union(saved.Terms.Keys,StringComparer.Ordinal)
                .Where(key=>dependencies.GetValueOrDefault(key)!=saved.Terms.GetValueOrDefault(key))
                .SelectMany(key=>TranslationGlossary.Inflections(key).Prepend(key))
                .Where(key=>key.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var pair in saved.Entries)
                if(pair.Value is {Reason:not null,GlossaryStamp:{Length:64}})previous[pair.Key]=pair.Value;
            proofState="verified";
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException){}
    }
    private static string BrandIdentity(string path)
    {
        try{return File.Exists(path)?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))):"";}
        catch(IOException){return Guid.NewGuid().ToString("N");}
        catch(UnauthorizedAccessException){return Guid.NewGuid().ToString("N");}
    }
    internal void Mark(string stage)
    {
        long ms=timer.ElapsedMilliseconds;
        AppLog.Write("rpg-session",$"step={stage} stageMs={ms-last} proof={proofState} loaded={previous.Count} proofHits={hits} evaluated={changes}");
        last=ms;
    }
    internal bool SameWorkspace(TranslationWorkspaceStore.Document document)
    {
        bool same=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document)).AsSpan().SequenceEqual(workspacePolicy);
        if(same)TranslationGlossary.StampScope.Share(document.Terms,terms);
        return same;
    }
    internal string Reason(string source,string text)=>reasons.GetOrAdd((source,text),p=>{
        if(p.Source.Contains('\0')||p.Value.Contains('\0'))return AutomaticTranslationQuality.Reason(p.Source,p.Value,settings,terms,EmbeddedTextSyntax.Rpg);
        string? edit=manual.GetValueOrDefault(p.Source),retry=requests.GetValueOrDefault(p.Source);
        string key=Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{p.Source}\0{p.Value}\0{edit?.Length??-1}:{edit}{retry?.Length??-1}:{retry}")));
        if(previous.TryGetValue(key,out var saved)&&!MayUseChangedTerm(p.Source))
        {
            TranslationGlossary.StampScope.Remember(terms,p.Source,saved.GlossaryStamp);
            visible[p.Source]=saved.Visible;
            if(Interlocked.Increment(ref proofCount)<=150000)current[key]=saved;
            Interlocked.Increment(ref hits);
            return saved.Reason;
        }
        string result=AutomaticTranslationQuality.Reason(p.Source,p.Value,settings,terms,EmbeddedTextSyntax.Rpg);
        bool allowed=visible.GetOrAdd(p.Source,languagePolicy.AllowsVisibleText);
        if(Interlocked.Increment(ref proofCount)<=150000)current[key]=new(result,TranslationGlossary.Stamp(terms,p.Source),allowed);
        Interlocked.Increment(ref changes);return result;
    });
    private bool MayUseChangedTerm(string source)
    {
        if(changedForms.Length==0)return false;
        string visibleSource=TranslationLanguagePolicy.Plain(source);
        foreach(string form in changedForms)
            if(source.Contains(form,StringComparison.OrdinalIgnoreCase)||visibleSource.Contains(form,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
    internal bool AllowsVisibleText(string source)
    {
        if(visibleLocale==languagePolicy.Tracker.Locale&&nativeTarget==languagePolicy.NativeTargetVisible&&visible.TryGetValue(source,out bool allowed))
            return allowed;
        return languagePolicy.AllowsVisibleText(source);
    }
    internal void CheckPrepared(IReadOnlyDictionary<string,CatalogTranslationPreparation.Entry> entries)
    {
        if(entries.Count<1024)return;
        Parallel.ForEach(entries,new ParallelOptions{MaxDegreeOfParallelism=Math.Min(8,Environment.ProcessorCount)},pair=>
        {
            if(pair.Value.GlossaryStamp is not null)Reason(pair.Key,pair.Value.Translation);
        });
        Mark("prepared-quality");
    }
    internal void Save()
    {
        if((changes==0&&changedForms.Length==0)||current.Count==0)return;
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            byte[] payload=JsonSerializer.SerializeToUtf8Bytes(new SavedValidation(dependencies,new(current,StringComparer.Ordinal)));
            if(payload.Length>23*1024*1024)return;
            var signature=ProtectedData.Protect(SHA256.HashData(payload),identity,DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new BinaryWriter(fs)){writer.Write(identity);writer.Write(signature.Length);writer.Write(signature);writer.Write(payload);}
            File.Move(temp,path,true);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or CryptographicException){}
        finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
