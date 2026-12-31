using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static partial class FusionGameFolders
{
    // Keep connections and credentials in the protected global store. Only the
    // selected profile identifier and game-specific overrides belong in a game backup.
    private sealed record Preferences(Dictionary<string,string>? GameProfiles,
        Dictionary<string,GameContentOverrides>? GameContent);
    private sealed record Selection(string? ProfileId,GameContentOverrides? Overrides);
    private sealed record LocalSettings(int Version,string Id,Selection Game,Selection? GenericTest);
    private static Preferences preferences=new(null,null);
    private static Dictionary<string,LibraryAnnotation> annotations=new();
    private static readonly Dictionary<string,LocalSettings> localSettings=new();
    private static bool metadataAvailable, preferencesAvailable;

    private static void LoadPreferences()
    {
        string path=Path.Combine(AppDataPaths.Root,"fusion-settings.json");
        AppDataPaths.RejectReparsePoints(path);
        localSettings.Clear();
        preferencesAvailable=metadataAvailable=false;
        if(!File.Exists(path))preferences=new(null,null);
        else
        {
            if(new FileInfo(path).Length>64*1024*1024)throw new InvalidDataException();
            preferences=JsonSerializer.Deserialize<Preferences>(AtomicDataRead.SnapshotText(path))??throw new InvalidDataException();
        }
        preferencesAvailable=true;
        string file=Path.Combine(AppDataPaths.Root,"game-library-notes.json");
        AppDataPaths.RejectReparsePoints(file);
        if(!File.Exists(file))annotations=new();
        else
        {
            if(new FileInfo(file).Length>4_000_000)throw new InvalidDataException();
            annotations=JsonSerializer.Deserialize<Dictionary<string,LibraryAnnotation>>(AtomicDataRead.SnapshotText(file))??throw new InvalidDataException();
        }
        metadataAvailable=true;
    }

    private static Selection Select(RecentGame game,string suffix)
    {
        string? profile=null;
        GameContentOverrides? content=null;
        foreach(string exe in new[]{game.ExePath}.Concat(game.FormerPaths??[]))
        {
            if(string.IsNullOrWhiteSpace(exe)||!Path.IsPathFullyQualified(exe))continue;
            string key=RecentGameStore.Normalize(exe).ToUpperInvariant()+suffix;
            profile??=preferences.GameProfiles?.GetValueOrDefault(key);
            content??=preferences.GameContent?.GetValueOrDefault(key);
        }
        profile??=preferences.GameProfiles?.GetValueOrDefault(Origin(game).ToUpperInvariant()+suffix);
        return new(profile,content);
    }

    private static LocalSettings Values(RecentGame game)
    {
        var test=Select(game,"|GENERIC-TEST");
        return new(1,game.Id,Select(game,""),test is {ProfileId:null,Overrides:null}?null:test);
    }

    private static byte[] CardData(RecentGame game,Index index)
    {
        var owner=index.TextOwners[Key(Origin(game))];
        return JsonSerializer.SerializeToUtf8Bytes(new {
            Version=1, game.Id, FolderId=Suffix.Match(index.Homes[game.Id]).Groups[1].Value,
            game.Name,game.NameSource,game.ExePath,game.FormerPaths,game.Saved,game.SavedAt,game.RecentAt,
            game.Cover,game.Icon,game.IconManual,game.CoverManual,game.CoverFrame,game.CoverOrigin,game.IconOrigin,
            game.IconPreference,game.CoverPreference,game.TranslationOrigin,TranslationFolder=index.Homes[owner]
        },Indented);
    }

    private static void SaveLocal(string path,byte[] updated)
    {
        AppDataPaths.RejectReparsePoints(path);
        bool existing=File.Exists(path);
        if(existing && new FileInfo(path).Length==updated.Length && File.ReadAllBytes(path).SequenceEqual(updated))return;
        TranslationStorage.WriteBytes(path,updated,existing?path+".previous":null);
    }

    private static void SaveSettings(string home,RecentGame game,bool checkDisk)
    {
        if(!preferencesAvailable)return;
        var selected=Values(game);
        if(!checkDisk && localSettings.GetValueOrDefault(game.Id)==selected)return;
        var path=Path.Combine(home,"settings.json");
        if(checkDisk && File.Exists(path))
        {
            AppDataPaths.RejectReparsePoints(path);
            if(new FileInfo(path).Length>1024*1024)throw new InvalidDataException();
            var saved=JsonSerializer.Deserialize<LocalSettings>(AtomicDataRead.SnapshotText(path));
            if(saved is not {Version:1,Game:not null}||saved.Id!=game.Id)throw new InvalidDataException();
            // A restored game folder may have no remaining global per-game entry.
            // Do not import a different profile's credentials or resurrect an explicit reset.
            if(selected.Game is {ProfileId:null,Overrides:null} && saved.Game!=selected.Game &&
                preferences.GameProfiles?.ContainsKey(game.ExePath.ToUpperInvariant())!=true)
                selected=selected with{Game=saved.Game};
        }
        SaveLocal(path,JsonSerializer.SerializeToUtf8Bytes(selected,Indented));
        localSettings[game.Id]=selected;
    }

    private static void SaveAnnotation(string home,string id)
    {
        if(!metadataAvailable)return;
        if(annotations.TryGetValue(id,out var entry))
            SaveLocal(Path.Combine(home,"library.json"),JsonSerializer.SerializeToUtf8Bytes(new {Version=1,Id=id,Entry=entry},Indented));
    }

    private static void SyncCard(RecentGame game,View view,bool full)
    {
        try
        {
            var home=At(view.Index,game.Id);
            SaveLocal(Path.Combine(home,"game.json"),CardData(game,view.Index));
            if(full)
            {
                SaveSettings(home,game,true);
                SaveAnnotation(home,game.Id);
            }
        }
        catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            // The library commit already succeeded. Keep the global record and report
            // failure rather than rolling it back or removing a newly committed cover.
            AppLog.Write("game-folders","Game metadata sync deferred",ex);
        }
    }

    internal static void ConfigurationSaved(FusionState state)
    {
        if(!Enabled)return;
        lock(Gate)
        {
            if(Active is not {} view)return;
            preferences=new(new(state.GameProfiles,IgnoreCase),new(state.GameContent,IgnoreCase));
            preferencesAvailable=true;
            foreach(var game in view.Games.Values)
            {
                try { SaveSettings(At(view.Index,game.Id),game,false); }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
                { AppLog.Write("game-folders","Game settings sync deferred",ex); }
            }
        }
    }

    internal static void LibrarySaved(Dictionary<string,LibraryAnnotation> values)
    {
        if(!Enabled)return;
        lock(Gate)
        {
            if(Active is not {} view)return;
            var previous=annotations;
            annotations=new(values);
            metadataAvailable=true;
            foreach(var (id,entry) in annotations)
            {
                if(!view.Games.ContainsKey(id)||previous.GetValueOrDefault(id)==entry)continue;
                try { SaveAnnotation(At(view.Index,id),id); }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException)
                { AppLog.Write("game-folders","Library note sync deferred",ex); }
            }
        }
    }

    internal static void RestoreReferences(FusionState state)
    {
        if(!Enabled)return;
        lock(Gate)
        {
            if(Active is not {} view)return;
            foreach(var (id,settings) in localSettings)
            {
                if(!view.Games.TryGetValue(id,out var game))continue;
                var current=Select(game,"");
                var key=game.ExePath.ToUpperInvariant();
                if(current.ProfileId==null&&settings.Game.ProfileId is {} profile&&state.Profiles.ContainsKey(profile))
                    state.GameProfiles.TryAdd(key,profile);
                if(current.Overrides==null && settings.Game.Overrides is {} values)
                    state.GameContent.TryAdd(key,values);
            }
        }
    }
}
