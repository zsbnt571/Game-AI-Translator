using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed class GameDialogueSpeakerHistory(string profilePath)
{
    private sealed record Document(int Version,string[] Speakers);
    private readonly string path=Path.Combine(Path.GetDirectoryName(profilePath)!,"dialogue-speakers-v1.json");
    private readonly object gate=new();
    private readonly HashSet<string> known=new(StringComparer.Ordinal);
    private readonly HashSet<string> persisted=new(StringComparer.Ordinal);
    private bool loaded,dirty;
    internal event Action? Changed;

    private HashSet<string> Read()
    {
        if(!File.Exists(path))return new(StringComparer.Ordinal);
        var doc=JsonSerializer.Deserialize<Document>(File.ReadAllBytes(path));
        if(doc is not {Version:1,Speakers:not null} || doc.Speakers.Any(id=>!GameCharacterBinding.ValidId(id)))
            throw new InvalidDataException("Invalid dialogue speaker history.");
        return new(doc.Speakers,StringComparer.Ordinal);
    }

    internal HashSet<string> Snapshot()
    {
        lock(gate)
        {
            if(!loaded)
                try { persisted.UnionWith(Read()); known.UnionWith(persisted); loaded=true; }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                { AppLog.Write("speaker-history","Unable to read dialogue speaker history",ex); }
            return new(known,StringComparer.Ordinal);
        }
    }

    internal void Remember(IEnumerable<string> speakers)
    {
        bool changed=false;
        lock(gate)
        {
            foreach(string id in speakers)if(GameCharacterBinding.ValidId(id))changed|=known.Add(id);
            dirty|=changed;
            if(!dirty)return;
            // Merge again under the cross-process lock so independent sessions only add IDs.
            using var mutex=new Mutex(false,@"Local\Fusion.SpeakerHistory."+GameCharacterBinding.Hash(path.ToUpperInvariant()));
            bool held=false;
            try
            {
                try { held=mutex.WaitOne(1000); } catch(AbandonedMutexException) { held=true; }
                if(held)
                {
                    var saved=Read();
                    if(!known.IsSubsetOf(saved))
                    {
                        saved.UnionWith(known);
                        TranslationStorage.WriteBytes(path,JsonSerializer.SerializeToUtf8Bytes(new Document(1,saved.Order(StringComparer.Ordinal).ToArray())));
                    }
                    dirty=false;
                    persisted.UnionWith(saved);
                    known.UnionWith(saved);
                    loaded=true;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            { AppLog.Write("speaker-history","Existing dialogue speaker history retained",ex); }
            finally { if(held)mutex.ReleaseMutex(); }
        }
        if(changed)Changed?.Invoke();
    }

    internal void Backfill(string exe,CancellationToken token)
    {
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var catalogRoot=Path.Combine(TranslationRoute.DataRoot(exe),"catalog-scan-182");
        if(Directory.Exists(catalogRoot))
            foreach(var file in Directory.EnumerateFiles(catalogRoot,"catalog-*.json",SearchOption.TopDirectoryOnly))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var saved=CatalogPersistence182.Read<CatalogRead182.Cache>(file);
                    if(saved is not {Version:1}||saved.Snapshot?.Source?.Core is not { Texts:not null, CharacterBindings:not null } core)continue;
                    var sources=core.Texts.ToHashSet(StringComparer.Ordinal);
                    foreach(var (source,actor) in core.CharacterBindings)
                        if(sources.Contains(source)&&actor is not null&&actor.Valid())ids.Add(actor.CharacterId);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                { AppLog.Write("speaker-history","Skipped unreadable catalog during speaker history import",ex); }
            }
        var root=Path.Combine(TranslationRoute.DataRoot(exe),"translations");
        var options=new EnumerationOptions {RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
        if(Directory.Exists(root))
            foreach(var file in Directory.EnumerateFiles(root,"*.characters-v1.json",options))
            {
                token.ThrowIfCancellationRequested();
                foreach(var entry in GameCharacterTranslationCache.Load(file).Snapshot().Values)ids.Add(entry.Character.CharacterId);
            }
        Remember(ids);
    }
}
