using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal static partial class FusionGameFolders
{
    // An automatically imported duplicate can be replaced by the original
    // card only while it still owns no user data. Recheck the physical folder
    // at commit time too. A missing settings snapshot is not evidence of that.
    internal static bool AllowsEmptyMerge(RecentGame game)
    {
        var view=Active;
        if(view==null)return true; // older layouts use BatchRelocation's legacy checks
        try
        {
            if(!view.Games.TryGetValue(game.Id,out var known)||!IgnoreCase.Equals(known.ExePath,game.ExePath)||
               !view.Index.Homes.TryGetValue(game.Id,out var leaf))return false;
            string home=Path.Combine(GamesRoot,leaf);
            if(!SameOwner(home,game.Id)||Protection(game,view.Games.Values.ToArray(),view,LinkedIds())!=DataPart.None)
                return false;
            var contents=Measure(home,game.Id);
            if(contents.Unsafe||!contents.Roots.Contains("settings.json",IgnoreCase))return false;
            foreach(var file in contents.Files)
            {
                if(file.Part==DataPart.Card)continue;
                // An automatically extracted EXE icon alone carries no edits.
                if(file.Part==DataPart.Art&&!game.IconManual&&game.Cover==null&&
                    file.Name.EndsWith(".icon.png",StringComparison.Ordinal)&&Path.GetFileName(file.Name)==game.Icon)continue;
                if(file.Part==DataPart.Media&&Path.GetFileName(file.Name)==".fusion-game-id")continue;
                if(file.Part==DataPart.Notes&&file.Name==@"notes\notes.json.lock"&&file.Bytes==0)continue;
                if(file.Name is not ("settings.json" or "settings.json.previous")||file.Bytes>1024*1024)return false;
                var document=JsonSerializer.Deserialize<LocalSettings>(AtomicDataRead.SnapshotText(Path.Combine(home,file.Name)));
                if(document is not {Version:1,Game:{ProfileId:null,Overrides:null},GenericTest:null}||document.Id!=game.Id)return false;
            }
            return ReferenceEquals(Active,view);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or JsonException or NotSupportedException)
        {return false;}
    }
}
