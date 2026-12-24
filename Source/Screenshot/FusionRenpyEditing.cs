using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private bool _renpyLoading;
    private JsonElement? _renpyEditingRow;
    private IGameDataConnection? _renpyEditingConnection;
    private int _renpySortColumn,_renpyValueOrder;
    private bool _renpySortDescending;
    private int _renpyNamesQueue;
    private void UpdateRenpySortPresentation()
    {
        
        string valueOrder=new[]{"开启优先","关闭优先","暂无记录优先"}[_renpyValueOrder];
        RenpySortStatus=_renpySortColumn==2?"当前值 · "+valueOrder:(_renpySortColumn==0?"译名":_renpySortColumn==1?"原文 / 路径":"生效范围")+(_renpySortDescending?" · 降序":" · 自然顺序");
        {NativeRenpyChanged?.Invoke();return;}
    }
    private JsonElement[] SelectedRenpyRows()=>NativeRenpy.Selected.OrderBy(row=>Array.IndexOf(NativeRenpy.Rows,row)).Select(row=>row.Source).ToArray();

    internal static int NaturalRenpyCompare(string left,string right)
    {
        var a=Regex.Split(left,@"(\d+)");var b=Regex.Split(right,@"(\d+)");
        for(int i=0;i<Math.Min(a.Length,b.Length);i++)
        {
            int result;
            if(i%2==1){string x=a[i].TrimStart('0'),y=b[i].TrimStart('0');result=x.Length.CompareTo(y.Length);if(result==0)result=string.CompareOrdinal(x,y);}
            else result=StringComparer.CurrentCultureIgnoreCase.Compare(a[i],b[i]);
            if(result!=0)return result;
        }
        return a.Length.CompareTo(b.Length);
    }
    private int CompareRenpyRows(JsonElement a,JsonElement b)
    {
        string x=a.GetProperty("name").GetString()!,y=b.GetProperty("name").GetString()!;int result;
        if(_renpySortColumn==2)
        {
            var av=a.GetProperty("value");var bv=b.GetProperty("value");
            int Rank(JsonElement v)=>v.ValueKind switch{JsonValueKind.True=>0,JsonValueKind.False=>1,JsonValueKind.Null=>2,_=>3};
            if(av.ValueKind==JsonValueKind.Number&&bv.ValueKind==JsonValueKind.Number)
                result=av.GetDouble().CompareTo(bv.GetDouble())*(_renpySortDescending?-1:1);
            else {int ar=Rank(av),br=Rank(bv);if(ar<3)ar=(ar-_renpyValueOrder+3)%3;if(br<3)br=(br-_renpyValueOrder+3)%3;result=ar.CompareTo(br);}
        }
        else {result=NaturalRenpyCompare(_renpySortColumn==0?RenpyDataLabel(x):_renpySortColumn==3?a.GetProperty("hint").ToString():x,_renpySortColumn==0?RenpyDataLabel(y):_renpySortColumn==3?b.GetProperty("hint").ToString():y);if(_renpySortDescending)result=-result;}
        return result!=0?result:NaturalRenpyCompare(x,y);
    }
    private async void QueueRenpyDataNames()
    {
        int round=++_renpyNamesQueue;
        try{await Task.Delay(350,_desktopLifetime.Token);if(!IsDisposed&&round==_renpyNamesQueue)RequestRenpyNamesCore(true);}
        catch(OperationCanceledException){}
    }
    private static bool RegisteredRenpyGalleryRow(JsonElement row) => row.TryGetProperty("registeredGallery",out var flag) && flag.ValueKind==JsonValueKind.True;
    private async Task WriteRenpyBatchAsync(bool value,bool gallery=false)
    {
        if(_renpyDataBusy||SelectedScriptTranslationSession()?.Enabled!=true||_selectedGame is not {} game||SelectedScriptTranslationSession()?.Connection is not {Connected:true} connection||!ReferenceEquals(connection,_renpyDataSnapshotConnection))return;
        var candidates=gallery?_renpyDataRows.Where(RegisteredRenpyGalleryRow):SelectedRenpyRows();
        var rows=candidates.Where(r=>r.GetProperty("kind").GetString()=="bool"&&r.GetProperty("value").ValueKind!=(value?JsonValueKind.True:JsonValueKind.False)).ToArray();
        if(rows.Length==0){RenpyHint=gallery?"没有待开启的画廊记录。":"请选择需要更改的开关项。数值项不会被批量开启或关闭。";return;}
        var changes=new JsonArray();foreach(var row in rows)changes.Add(new JsonObject{["entry"]=row.GetProperty("id").GetString(),["value"]=value});
        _renpyDataBusy=true;RenderRenpyModificationState();
        try
        {
            if(!_renpyDataBackups.ContainsKey(connection))
            {
                if(string.IsNullOrWhiteSpace(_renpyDataSaveDirectory))throw new IOException("请先刷新数据。");
                string savedir=_renpyDataSaveDirectory,backup=Path.Combine(GameRelocation.For(game.ExePath,p=>Path.Combine(RenpyGameAdapter.Storage(p),"save-backups")),DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
                await Task.Run(()=>BackupRenpySaveLocations(game.ExePath,savedir,backup));_renpyDataBackups[connection]=backup;
            }
            if(!IsCurrentRenpyConnection(game.ExePath,connection))return;
            _renpySnapshotsCache.Invalidate(connection);
            await connection.RequestAsync(new(){["op"]="dataSetMany",["changes"]=changes});
            if(!IsCurrentRenpyConnection(game.ExePath,connection))return;
            await LoadRenpySnapshotAsync(game.ExePath,connection);
            RenpyHint=$"已{(value?"开启":"关闭")} {rows.Length} 项，可一次撤销本批修改。画廊请重新打开查看。";
        }
        catch(Exception ex){if(IsCurrentRenpyConnection(game.ExePath,connection))RenpyHint=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{_renpyDataBusy=false;RenderRenpyModificationState();}
    }
}
