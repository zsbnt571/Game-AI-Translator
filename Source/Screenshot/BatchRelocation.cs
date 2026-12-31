using C=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal static class BatchRelocation
{
    internal sealed record Row(RecentGame Game,string Path,string Status,string? EmptyId=null,string? Reason=null)
    {
        internal LibraryRelocationTarget? Target{get;init;}
        internal string? Engine{get;init;}
        internal bool Apply=>Status is "找到" or "合并空记录";
        public override string ToString()=>UiLanguage.Text(Status)+(Reason==null?"":" ("+Reason+")")+"   "+Game.Name+"\n"+Game.ExePath+"  →  "+Path;
    }
    private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    internal static bool Compatible(string expected,string detected,bool hasFolder)
    {
        // A placeholder describes path availability, not the engine. A refined
        // wrapper identification is safe only with independent folder evidence.
        if(EngineStructureDetection.NeedsRefresh(expected)||expected=="游戏文件不可用")return hasFolder;
        return Same.Equals(expected,detected)||
            hasFolder&&Same.Equals(expected,"NW.js / NW.js")&&Same.Equals(detected,"Construct 2 / NW.js");
    }
    internal static bool Empty(RecentGame g)
    {
        var meta=new LibraryMetadata();
        var tags=new LibraryTagStore();
        var note=meta.Get(g.Id);
        if(meta.Notice.Length!=0||tags.Notice.Length!=0||g.TranslationOrigin!=null||g.FormerPaths!=null||
            g.IconManual||g.CoverManual||g.NameSource=="manual"||g.RecentAt!=null||note.Bookmark||note.Note.Length!=0||
            g.Cover!=null||g.CoverPreference!=null||g.IconPreference!=null||g.CoverFrame!=null||g.CoverSourceUrl!=null||
            g.ArtworkVersion!=0||note.ChineseNameSource=="manual"||note.LocalizedNames?.Values.Any(n=>n.Source=="manual")==true||
            note.Tags.Length!=0||File.Exists(new GameNotesStore().PathFor(g.Id))||
            tags.Snapshot.Games.TryGetValue(g.Id,out var groups)&&groups.Values.Any(a=>a.Length!=0))return false;
        return FusionGameFolders.AllowsEmptyMerge(g)&&MixedGameTranslation.Read(g.ExePath).Editions.Length==0 &&
            !Directory.Exists(Path.Combine(TranslationCacheReset.TextRoot(g.ExePath),"translation-workspace")) &&
            !Directory.Exists(TranslationCacheReset.DirectoryFor(g.ExePath));
    }
    internal static List<Row> Preview(RecentGame[] all,string target,string? root=null)
    {
        var meta=new LibraryMetadata();
        var scan=LibraryImport.Scan([target]);
        var paths=scan.Games.ToLookup(p=>Path.GetFileName(p),Same);
        var result=new List<Row>();
        foreach(var g in all)
        {
            string? relative=root==null?null:Path.GetRelativePath(root,g.ExePath);
            if(relative!=null&&(Path.IsPathRooted(relative)||relative.StartsWith(@"..\")))continue;
            bool exists=File.Exists(g.ExePath);
            var matches=paths[Path.GetFileName(g.ExePath)].Where(p=>!Same.Equals(p,g.ExePath)&&
                (relative!=null?Same.Equals(Path.GetRelativePath(target,p),relative):
                 Same.Equals(Path.GetFileName(Path.GetDirectoryName(g.ExePath)),Path.GetFileName(Path.GetDirectoryName(p))))).ToList();
            if(exists)
            {
                if(matches.Count>0)result.Add(new(g,string.Join("\n",matches),"原位置仍在，跳过"));
                continue;
            }
            if(matches.Count!=1||scan.Limited)
            {
                if(matches.Count==0&&!scan.Limited)result.Add(new(g,"","找不到"));
                else result.Add(new(g,string.Join("\n",matches),"有冲突",Reason:UiLanguage.Text(scan.Limited?
                    "扫描未完成，无法确认唯一位置":"找到多个候选路径")));
                continue;
            }
            string path=matches[0];
            try
            {
                var snapshot=LibraryRelocationTarget.Capture(path);
                var detected=GameDetector.Detect(path);
                string expected=meta.Get(g.Id).Engine;
                var occupied=all.FirstOrDefault(x=>Same.Equals(x.ExePath,path));
                bool hasFolder=relative!=null?relative.Contains(Path.DirectorySeparatorChar):
                    !string.IsNullOrWhiteSpace(Path.GetFileName(Path.GetDirectoryName(path)));
                if(!Compatible(expected,detected.Engine,hasFolder))
                    result.Add(new(g,path,"有冲突",Reason:!hasFolder&&(EngineStructureDetection.NeedsRefresh(expected)||expected=="游戏文件不可用")
                        ?UiLanguage.Text("没有足够的路径信息")
                        :UiLanguage.Text("引擎不同")+" "+UiLanguage.Text(expected)+" → "+UiLanguage.Text(detected.Engine)));
                else if(occupied==null)result.Add(new(g,path,"找到"){Target=snapshot,Engine=detected.Engine});
                else if(Empty(occupied))result.Add(new(g,path,"合并空记录",occupied.Id){Target=snapshot,Engine=detected.Engine});
                else result.Add(new(g,path,"新记录已有数据，跳过"));
            }
            catch{result.Add(new(g,path,"有冲突",Reason:UiLanguage.Text("识别失败")));}
        }
        var ambiguous=result.Where(x=>x.Apply).GroupBy(x=>x.Path,Same).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(Same);
        return result.Select(x=>ambiguous.Contains(x.Path)?x with{Status="有冲突",Reason=UiLanguage.Text("多条记录指向同一位置")}:x).ToList();
    }
    internal static RecentGame Apply(RecentGameStore store,CatalogJobs182 jobs,Row row)
    {
        if(!row.Apply||File.Exists(row.Game.ExePath)||!File.Exists(row.Path)||
           jobs.Snapshot().Any(j=>Same.Equals(j.Game.ExePath,row.Path)))
            throw new IOException(UiLanguage.Text("有冲突"));
        if(row.Target is not {} selected||!Same.Equals(selected.Exe,row.Path))
            throw new IOException(UiLanguage.Text("程序或记录已变化，请重新查找。"));
        selected.Verify();
        var detected=GameDetector.Detect(row.Path);
        if(!Same.Equals(row.Engine,detected.Engine))
            throw new IOException(UiLanguage.Text("程序或记录已变化，请重新查找。"));
        if(FusionAdapterInstaller.ProcessState(detected)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出此游戏目录中的所有程序。"));
        return jobs.Move(row.Game,detected,()=>store.RelocateExisting(row.Game.Id,row.Path,row.EmptyId,row.Game.ExePath,selected,true));
    }
}

internal sealed class MovePreviewWindow:NativeDialogWindow
{
    internal MovePreviewWindow(List<BatchRelocation.Row> rows):base("批量重新定位",850,560)
    {
        string counts=string.Join("   ",new[]{"找到","找不到","有冲突","合并空记录","原位置仍在，跳过","新记录已有数据，跳过"}
            .Select(k=>UiLanguage.Text(k)+" "+rows.Count(r=>r.Status==k)));
        var list=new C.TextBox{IsReadOnly=true,TextWrapping=System.Windows.TextWrapping.Wrap,
            VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,MaxHeight=340,
            Text=string.Join("\n\n",rows.OrderByDescending(r=>r.Apply))};
        Content=NativeDialogControls.Layout(NativeDialogControls.Column(NativeDialogControls.Text(counts,localize:false),list),
            NativeDialogControls.Row(ResultButton("取消",System.Windows.Forms.DialogResult.Cancel),
                ResultButton(rows.Any(x=>x.EmptyId!=null)?"确认更改并合并列出的空记录":"使用所选路径",System.Windows.Forms.DialogResult.OK)));
    }
}

public sealed partial class MainForm
{
    private async Task<bool> MoveLibraryAsync(string? target=null,string? root=null)
    {
        if(target==null)
        {
            using var picker=new FolderBrowserDialog{Description=UiLanguage.Text("批量重新定位"),UseDescriptionForTitle=true};
            if(picker.ShowDialog(this)!=System.Windows.Forms.DialogResult.OK)return false;
            target=picker.SelectedPath;
        }
        var store=await RecentStore();
        var rows=await Task.Run(()=>BatchRelocation.Preview(store.SnapshotAll(),target,root));
        using var preview=new MovePreviewWindow(rows);
        if(preview.ShowDialog(this)!=System.Windows.Forms.DialogResult.OK)return false;
        var jobs=OfflineJobs();
        var errors=new List<string>();
        foreach(var row in rows.Where(r=>r.Apply))
        {
            try{await Task.Run(()=>BatchRelocation.Apply(store,jobs,row));}
            catch(Exception e){errors.Add(row.Game.Name+" — "+e.Message);}
        }
        ScheduleLibraryRefresh();
        if(errors.Count!=0)AppDialog.Show(this,"批量重新定位",string.Join("\n",errors.Take(20)),AppDialogKind.Warning);
        return errors.Count==0&&rows.All(x=>x.Apply);
    }
}
