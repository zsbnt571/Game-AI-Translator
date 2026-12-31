using System.Text.RegularExpressions;
using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal static class VersionMaterials
{
    private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    internal static string? VersionStem(string path)
    {
        var folder=Path.GetFileName(Path.GetDirectoryName(path))??"";
        var text=Regex.Replace(folder,@"(?i)[ _.-]+(?:version[ _.-]*|v)?\d+(?:\.\d+){1,6}(?:[a-z])?(?:[-_ ](?:win(?:dows)?(?:32|64)?|pc|x64|x86))*$","");
        return text==folder?null:text;
    }

    // A project-specific managed manifest is independent of the generic engine
    // launcher. No package decryption, no trusting a short display name alone.
    private static bool ManagedProject(string exe,string stem)
    {
        if(!File.Exists(Path.ChangeExtension(exe,".pck")))return false;
        var folder=Path.GetDirectoryName(exe)!;
        foreach(var arch in new[]{"x86_64","x86_32","arm64"})
        {
            var data=Path.Combine(folder,"data_"+stem+"_windows_"+arch);
            var deps=Path.Combine(data,stem+".deps.json");
            if(!File.Exists(Path.Combine(data,stem+".dll"))||!File.Exists(Path.Combine(data,stem+".runtimeconfig.json"))||
                !File.Exists(deps)||new FileInfo(deps).Length>2_000_000)continue;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(deps));
            if(doc.RootElement.TryGetProperty("libraries",out var libs)&&libs.ValueKind==JsonValueKind.Object&&
                libs.EnumerateObject().Any(x=>x.Name.StartsWith(stem+"/",StringComparison.OrdinalIgnoreCase)
                    &&x.Value.ValueKind==JsonValueKind.Object&&x.Value.TryGetProperty("type",out var t)&&t.ToString()=="project"))return true;
        }
        return false;
    }

    internal static bool HasSettings(FusionState state,string path)
    {
        var key=FusionConfiguration.GameProfileKey(path);
        return state.GameContent.ContainsKey(key)||state.GameProfiles.ContainsKey(key)
            ||File.Exists(Path.Combine(GameFontSettings.Storage(path),"font-size.json"))
            ||File.Exists(Path.Combine(GameFontSettings.Storage(path),"preference.json"));
    }
    internal static bool CanReceive(RecentGame g,FusionState state)
    {
        var meta=new LibraryMetadata();
        var note=meta.Get(g.Id);
        return meta.Notice.Length==0&&g.SelectedAt==default&&g.Cover==null&&g.CoverFrame==null&&g.CoverSourceUrl==null&&
            g.CoverPreference==null&&g.IconPreference==null&&g.ArtworkVersion==0&&
            note.ChineseNameSource!="manual"&&note.LocalizedNames?.Values.Any(n=>n.Source=="manual")!=true&&
            !HasSettings(state,g.ExePath)&&BatchRelocation.Empty(g);
    }
    internal static RecentGame? Find(GameInfo game,RecentGame incoming,RecentGame[] all,FusionState state,
        TranslationVersionSuggestions.ImportComparison comparison,ApiSettings basis,CancellationToken ct)
    {
        var stem=Path.GetFileNameWithoutExtension(game.ExePath);
        if(!CanReceive(incoming,state))return null;
        var meta=new LibraryMetadata();
        var tags=new LibraryTagStore();
        if(meta.Notice.Length!=0||tags.Notice.Length!=0)return null;
        RecentGame? found=null;
        foreach(var old in all)
        {
            ct.ThrowIfCancellationRequested();
            if(old.Id==incoming.Id||!old.Saved||!File.Exists(old.ExePath))continue;
            var other=Path.GetFileNameWithoutExtension(old.ExePath);
            bool sameStem=Same.Equals(stem,other)&&TranslationVersionSuggestions.Specific(stem);
            if(!sameStem&&!TranslationVersionSuggestions.NameMatch(game.Name,old.Name))continue;
            var note=meta.Get(old.Id);
            if(old.Cover==null&&!old.IconManual&&old.NameSource!="manual"&&old.CoverPreference==null&&old.IconPreference==null&&!note.Bookmark&&note.Note.Length==0&&note.Tags.Length==0
                &&note.ChineseNameSource!="manual"&&!tags.Snapshot.Games.ContainsKey(old.Id)&&!HasSettings(state,old.ExePath)
                &&!File.Exists(new GameNotesStore().PathFor(old.Id)))continue;
            try
            {
                var prior=GameDetector.Detect(old.ExePath);
                if(!Same.Equals(prior.Engine,game.Engine))continue;
                bool strong=sameStem&&VersionStem(game.ExePath) is {} label&&Same.Equals(label,stem)
                    &&Same.Equals(label,VersionStem(old.ExePath))&&ManagedProject(game.ExePath,stem)&&ManagedProject(old.ExePath,other);
                if(!strong)
                {
                    var before=TranslationVersionSuggestions.SavedOriginals(old.ExePath);
                    if(before.Count<8&&OfflineTranslationCapabilities.Inspect(prior).CanRead)
                    {
                        using var read=new CatalogScan182(old.ExePath,comparisonOnly:true);
                        before=TranslationVersionSuggestions.GameOriginals(CatalogTranslationPreparation.ReadCatalog(prior,basis,ct).Entries)
                            .ToHashSet(StringComparer.Ordinal);
                    }
                    if(before.Count<8||comparison.ForVersion(game,basis,ct) is not {} cur||
                        !TranslationVersionSuggestions.Overlaps(cur.Originals,before))continue;
                }
                if(found!=null)return null; // ambiguous, never pick a version silently
                found=old;
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidDataException){}
        }
        return found;
    }

    internal static void Apply(RecentGameStore store,RecentGame prior,RecentGame added,FusionConfiguration config,GameInfo game,CancellationToken ct,bool copyProfile=true)
    {
        if(store.Find(prior.ExePath)?.Id!=prior.Id||store.Find(added.ExePath) is not {} dest||dest.Id!=added.Id||
           !CanReceive(dest,config.State))throw new IOException("游戏库已有更新，请刷新后再保存。");
        var metadata=new LibraryMetadata();
        var tags=new LibraryTagStore();
        var note=metadata.Get(prior.Id);
        if(metadata.Notice.Length!=0||tags.Notice.Length!=0)throw new IOException(UiLanguage.Text("游戏资料无法读取。"));
        var key=FusionConfiguration.GameProfileKey(added.ExePath);
        var profile=config.GameProfileId(copyProfile?prior.ExePath:added.ExePath);
        var notes=new GameNotesStore();
        var longNote=notes.Read(prior.Id);
        var overrides=config.GameOverrides(prior.ExePath);
        int size=GameFontSize.Read(prior.ExePath);
        var font=GameFontSettings.Read(prior.ExePath);
        ct.ThrowIfCancellationRequested();
        if(prior.Cover!=null)
        {
            using var photo=store.ReadImage(prior,true)??throw new IOException(UiLanguage.Text("无法读取游戏封面。"));
            if(!store.SaveImage(dest,photo,true,null,ct,manual:prior.CoverManual,origin:prior.CoverOrigin,sourceUrl:prior.CoverSourceUrl,frame:prior.CoverFrame))
                throw new IOException("游戏库已有更新，请刷新后再保存。");
        }
        if(prior.IconManual&&prior.Icon!=null)
        {
            using var icon=store.ReadImage(prior,false)??throw new IOException(UiLanguage.Text("游戏资料无法读取。"));
            if(!store.SaveImage(store.Find(dest.ExePath)!,icon,false,null,ct,manual:true,origin:prior.IconOrigin,sourceUrl:prior.IconSourceUrl))
                throw new IOException(UiLanguage.Text("游戏库已有更新，请刷新后再保存。"));
        }
        if(longNote.Revision.Length>0)notes.Save(dest.Id,longNote.Text,"",longNote.Paragraphs);
        if(prior.NameSource=="manual")store.SetDisplayName(dest.Id,prior.Name,true);
        metadata.UpdateMany([dest.Id],current=>current with{
            Bookmark=current.Bookmark||note.Bookmark,Note=current.Note.Length==0?note.Note:current.Note,
            Color=current.Note.Length==0?note.Color:current.Color,Tags=current.Tags.Length==0?note.Tags:current.Tags,
            ChineseName=note.ChineseNameSource=="manual"?note.ChineseName:current.ChineseName,
            ChineseNameSource=note.ChineseNameSource=="manual"?"manual":current.ChineseNameSource,
            LocalizedNames=note.LocalizedNames?.Values.Any(n=>n.Source=="manual")==true?note.LocalizedNames:current.LocalizedNames});
        if(tags.Snapshot.Games.TryGetValue(prior.Id,out var existing))
        {
            var changes=existing.Where(kv=>tags.Snapshot.Groups.Any(g=>g.Id==kv.Key&&g.Source!="external")).ToDictionary(kv=>kv.Key,kv=>kv.Value);
            if(changes.Count>0)tags.SetGameGroups([dest.Id],changes);
        }
        if(size>0&&GameFontSize.Supports(game))GameFontSize.Save(dest.ExePath,size);
        if(font.Custom&&GameFontSettings.Supports(game))GameFontSettings.Save(game,true,font.Family,font.Path);
        config.Change(next=>{
            FreeTranslationProfiles.Materialize(next,profile);
            next.GameProfiles.TryAdd(key,profile);
            if(overrides!=new GameContentOverrides())next.GameContent.TryAdd(key,overrides);
        });
    }
}
