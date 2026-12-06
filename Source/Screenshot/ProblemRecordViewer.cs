using System.Diagnostics;
using System.Text.Json;
using WC=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private void OpenProblemRecords()
    {
        if(_selectedGame is not {} game)return;
        var window=new NativeDialogWindow("问题报告",820,500);
        var list=new WC.ListBox();
        var key=ProblemRecordStore.GameKey(game.ExePath);
        foreach(var dir in ProblemRecordStore.Records(key)){
            try{
                string file=Path.Combine(dir.FullName,"record.json");AppDataPaths.RejectReparsePoints(file);
                using var json=JsonDocument.Parse(File.ReadAllBytes(file));
                var r=json.RootElement.GetProperty("record");
                var timestamp=DateTimeOffset.FromUnixTimeMilliseconds(r.GetProperty("time").GetInt64()).LocalDateTime;
                string reason=r.GetProperty("reason").GetString() switch{
                    "unpainted"=>"收到译文后未显示","no-reply"=>"打完后尚无回复","repeat"=>"重复发送","quality"=>"译文被退回",
                    "fragment"=>"发送了打字半句","mixed"=>"同页部分漏翻",_=>"手动记录"};
                var rows=r.GetProperty("lines");
                var excerpt=rows.GetArrayLength()>0?rows[0].GetProperty("text").GetString():
                    r.TryGetProperty("trigger",out var trig)&&trig.ValueKind==JsonValueKind.Object?trig.GetProperty("text").GetString():"";
                list.Items.Add(new WC.ListBoxItem{Tag=dir.FullName,Content=timestamp.ToString("g")+"    "+UiLanguage.Text(reason)+"    "+string.Concat((excerpt??"").Take(100))});
            }catch(Exception e){AppLog.Write("translation","problem-list "+e.GetType().Name);}
        }
        void Open(){if(list.SelectedItem is WC.ListBoxItem {Tag:string folder}&&Directory.Exists(folder)){
            AppDataPaths.RejectReparsePoints(folder);Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});}}
        list.MouseDoubleClick+=(_,_)=>Open();
        window.Content=NativeDialogControls.Layout(list,NativeDialogControls.Row(NativeDialogControls.Button("打开所在文件夹",Open),NativeDialogControls.Button("关闭",window.Close)),false);
        window.ShowDialog(this);
    }

    private string PageStatisticsForSelected()
    {
        if(_selectedGame is not {} game)return "";
        string folder=Path.Combine(AppDataPaths.Root,"diagnostics","page-statistics",ProblemRecordStore.GameKey(game.ExePath));
        try{
            AppDataPaths.RejectReparsePoints(folder);
            if(!Directory.Exists(folder))return "";
            var rows=new List<DialoguePageEvidence.Totals>();
            foreach(string file in Directory.GetFiles(folder,"*.json").OrderDescending(StringComparer.Ordinal)){
                AppDataPaths.RejectReparsePoints(file);
                if(JsonSerializer.Deserialize<DialoguePageEvidence.Totals>(File.ReadAllBytes(file)) is {} row)rows.Add(row);
            }
            if(rows.Count==0)return "";
            string Format(IEnumerable<DialoguePageEvidence.Totals> batch){
                var items=batch.ToArray();long pages=items.Sum(x=>x.Pages),prep=items.Sum(x=>x.Prepared),cache=items.Sum(x=>x.Cached),
                    ahead=items.Sum(x=>x.Ahead),live=items.Sum(x=>x.Live),waits=items.Sum(x=>x.Waits);
                return UiLanguage.FormatTemplate("共 {0} 页，提前就位 {1}%。整款预译 {2}，已有缓存 {3}，预读 {4}，实时 {5}。平均等待 {6} 毫秒，最长 {7} 毫秒。预读已用 {8}，未用 {9}。",
                    pages,pages==0?0:Math.Round(100d*(prep+cache+ahead+live)/pages,1),prep,cache,ahead,live,
                    waits==0?0:items.Sum(x=>x.SumMs)/waits,items.Max(x=>x.MaxMs),items.Sum(x=>x.Used),items.Sum(x=>x.Unused));
            }
            return Environment.NewLine+Environment.NewLine+UiLanguage.Text("最近一次游玩")+"  "+Format(rows.Take(1))+Environment.NewLine+UiLanguage.Text("累计游玩")+"  "+Format(rows);
        }catch(Exception e){AppLog.Write("translation","statistics-read "+e.GetType().Name);return "";}
    }
}
