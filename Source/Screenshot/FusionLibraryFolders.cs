namespace ScreenshotTranslationUiTester;

internal static class LibraryFolders
{
    internal static bool Contains(string root,string exe)
    {
        try{return Path.GetFullPath(exe).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    internal static bool Contains(LibraryFolder folder,RecentGame game)=>folder.Root is {Length:>0} root?Contains(root,game.ExePath)&&!(folder.ExcludedGames??[]).Contains(game.Id,StringComparer.OrdinalIgnoreCase):(folder.Games??[]).Contains(game.Id,StringComparer.OrdinalIgnoreCase);
    internal static string DisplayName(LibraryFolder folder)=>folder.Root is {Length:>0} root&&!Directory.Exists(root)?
        folder.Name+" · "+UiLanguage.Text("找不到这个目录"):folder.Name;
    internal static string? SuggestRoot(LibraryFolder folder,IEnumerable<RecentGame> games)
    {
        if(folder.Root is not {Length:>0} old||Directory.Exists(old)||!Path.IsPathFullyQualified(old))return null;
        var candidates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string relativeRoot=Path.GetRelativePath(Path.GetPathRoot(old)!,old);
        if(relativeRoot==".")return null;
        foreach(var game in games){
            string exe=game.ExePath;
            if((folder.ExcludedGames??[]).Contains(game.Id,StringComparer.OrdinalIgnoreCase))continue;
            if(!Path.IsPathFullyQualified(exe))continue;
            string? root=null;
            if(game.TranslationOrigin is {Length:>0} origin&&Contains(old,origin)){
                string suffix=Path.DirectorySeparatorChar+Path.GetRelativePath(old,origin);
                if(!exe.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))return null;
                root=exe[..^suffix.Length];
            }else{
                // With no retained original path the only positive evidence is
                // the complete volume-relative root at the same position.
                string moved=Path.Combine(Path.GetPathRoot(exe)!,relativeRoot);
                if(Contains(moved,exe))root=moved;
                else if((folder.Games??[]).Contains(game.Id,StringComparer.OrdinalIgnoreCase))return null;
            }
            if(root is null)continue;
            if(!File.Exists(exe)||!Directory.Exists(root))return null;
            candidates.Add(root);
            if(candidates.Count>1)return null;
        }
        return candidates.SingleOrDefault();
    }
    internal static LibraryFolder[] All(LibraryPreferences preferences)=>preferences.Folders??[];
}

public sealed partial class MainForm
{
    private string _libraryCollection="";
    private readonly WorkspaceMenu _folderContext=new();
    private string? AskLibraryFolderName(string title,string initial="",string label="文件夹名称")
    {
        return AskNativeLibraryName(title,initial,label);
    }
    private void SaveLibraryFolders(IEnumerable<LibraryFolder> folders)
    {
        var next=_libraryPreferences with{Folders=folders.ToArray()};LibraryPreferencesStore.Save(next);_libraryPreferences=next;ScheduleLibraryRefresh();
    }
    private void RegisterLibraryRoots(IEnumerable<string> roots)
    {
        var folders=LibraryFolders.All(_libraryPreferences).ToList();bool changed=false;
        foreach(var root in roots.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(folders.Any(f=>string.Equals(f.Root,root,StringComparison.OrdinalIgnoreCase)))continue;
            folders.Add(new(Guid.NewGuid().ToString("N"),LibrarySections.FolderName(root),root));changed=true;
        }
        if(changed)SaveLibraryFolders(folders);
    }
    private async Task ChooseLibraryRootAsync()
    {
        using var dialog=new FolderBrowserDialog{Description=UiLanguage.Text("选择存放多个游戏的总目录；包括其中所有子文件夹"),UseDescriptionForTitle=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try{RegisterLibraryRoots([dialog.SelectedPath]);await ImportLibraryFolderAsync(dialog.SelectedPath);}catch(Exception ex){ShowFusionError(ex);}
    }
    private async Task RelocateLibraryFolderAsync(LibraryFolder folder,bool suggest=true)
    {
        try{
            if(folder.Root is null||Directory.Exists(folder.Root))return;
            var store=await RecentStore();
            string? target=suggest?await Task.Run(()=>LibraryFolders.SuggestRoot(folder,store.SnapshotAll())):null;
            if(IsDisposed)return;
            if(target is not null){
                string message=UiLanguage.FormatTemplate("这些游戏现在在 {0}，要把库目录改过去吗？",target);
                if(AppDialog.Show(this,UiLanguage.Text("重新定位此目录"),message,AppDialogKind.Confirmation)!=DialogResult.Yes)return;
            }else{
                using var picker=new FolderBrowserDialog{Description=UiLanguage.Text("重新定位此目录"),UseDescriptionForTitle=true};
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                target=Path.GetFullPath(picker.SelectedPath);
            }
            var latest=LibraryPreferencesStore.Load();var folders=LibraryFolders.All(latest);
            if(!Directory.Exists(target)||Directory.Exists(folder.Root)||!folders.Any(f=>f.Id==folder.Id&&f.Root==folder.Root))return;
            if(folders.Any(f=>f.Id!=folder.Id&&string.Equals(f.Root,target,StringComparison.OrdinalIgnoreCase))){
                DesktopStatus=UiLanguage.Text("此位置已登记为库目录。");return;
            }
            if(!await MoveLibraryAsync(target,folder.Root))return;
            GameRelocation.Backup(Path.Combine(AppDataPaths.Root,"library-preferences.json"));
            var next=latest with{Folders=folders.Select(f=>f.Id==folder.Id?f with{Root=target}:f).ToArray()};
            LibraryPreferencesStore.Save(next);_libraryPreferences=next;ScheduleLibraryRefresh();
        }catch(Exception ex){ShowFusionError(ex);}
    }
    private async void ShowLibraryFolderContext(LibraryNavigationTarget target,Point point)
    {
        if(target.Kind=="game")
        {
            try{var store=await RecentStore();if(!IsDisposed&&store.Find(target.Value) is {} game)ShowLibraryGameContextMenu(game,point,_libraryNavigation as Control,true,_libraryNavigation.NativeView);}
            catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
            return;
        }
        if(target.Kind=="collection"&&LibraryCategories.LegacyCollections(_libraryPreferences).FirstOrDefault(f=>f.Id==target.Value) is {} legacy)
        {ShowLibraryCategoryContext(new("tag",legacy.Name),point);return;}
        if(target.Kind is "tag" or "new-category"||target is {Kind:"heading",Value:"categories"})
        {ShowLibraryCategoryContext(target,point);return;}
        if(target.Kind is "tag-browser" or "group-tag" or "tag-settings"||target is {Kind:"heading",Value:"tag-primary" or "tag-secondary"})
        {
            _folderContext.ClearActions();_folderContext.Font=Font;
            _folderContext.AddAction("管理标签组","tag",(_,_)=>ManageLibraryTags());
            WpfNativeMenus.Show(_folderContext,point:point,nativeAnchor:_libraryNavigation.NativeView);
            return;
        }
        _folderContext.ClearActions();_folderContext.Font=Font;
        _folderContext.AddAction("添加游戏总目录…","folder",async(_,_)=>await ChooseLibraryRootAsync());
        if(target.Kind=="collection"&&LibraryFolders.All(_libraryPreferences).FirstOrDefault(f=>f.Id==target.Value) is { } folder)
        {
            _folderContext.Items.Add(new ToolStripSeparator());
            _folderContext.AddAction("重命名","edit",(_,_)=>{var name=AskLibraryFolderName("重命名文件夹",folder.Name);if(name is null)return;try{SaveLibraryFolders(LibraryFolders.All(_libraryPreferences).Select(f=>f.Id==folder.Id?f with{Name=name}:f));}catch(Exception ex){ShowFusionError(ex);}});
            if(folder.Root is not null&&!Directory.Exists(folder.Root)){
                _folderContext.AddAction("重新定位此目录","folder",async(_,_)=>await RelocateLibraryFolderAsync(folder));
                _folderContext.AddAction("手动选择位置…","folder",async(_,_)=>await RelocateLibraryFolderAsync(folder,false));
            }
            else if(folder.Root is not null)_folderContext.AddAction("扫描此目录","search",async(_,_)=>await ImportLibraryFolderAsync(folder.Root));
            _folderContext.AddAction("删除游戏库文件夹","trash",(_,_)=>
            {
                try
                {
                    SaveLibraryFolders(LibraryFolders.All(_libraryPreferences).Where(f=>f.Id!=folder.Id));
                    var next=_libraryPreferences with{RecentSection=_libraryPreferences.RecentSection=="collection:"+folder.Id?"recent":_libraryPreferences.RecentSection,MainSection=_libraryPreferences.MainSection=="collection:"+folder.Id?"all":_libraryPreferences.MainSection};
                    LibraryPreferencesStore.Save(next);_libraryPreferences=next;if(_libraryCollection==folder.Id)NavigateLibrary(new("scope","home"));
                    DesktopStatus="已删除库内文件夹，游戏和磁盘文件保留。";
                }catch(Exception ex){ShowFusionError(ex);}
            });
        }
        WpfNativeMenus.Show(_folderContext,point:point,nativeAnchor:_libraryNavigation.NativeView);
    }
}
