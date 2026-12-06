namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private readonly RenpyNumericFinder _renpyNumericFinder=new();
    private bool _renpyDataMainMenu;
    private IGameDataConnection? _renpyDataConnection;
    private IGameDataConnection? _renpyDataSnapshotConnection;
    private bool IsCurrentRenpyConnection(string path,IGameDataConnection connection)=>!IsDisposed&&!Disposing&&SameGame(_selectedGame?.ExePath,path)&&
        connection.Connected&&SelectedScriptTranslationSession()?.Enabled==true&&ReferenceEquals(SelectedScriptTranslationSession()?.Connection,connection);

    private void ClearRenpyNumericSession(string reason)
    {
        bool active=_renpyNumericFinder.Active;_renpyNumericFinder.ClearSession();_renpyDataMainMenu=false;
        if(active||reason.Length>0)RenpyFinderStatus=reason.Length>0?reason:"游戏连接已变化，请重新开始查找。";
    }
    private async Task RunRenpyNumericFinderAsync(bool begin)
    {
        if(_renpyDataBusy||SelectedScriptTranslationSession()?.Enabled!=true||_selectedGame is not {} game||SelectedScriptTranslationSession()?.Connection is not {Connected:true} connection)return;
        string input=RenpyFinderInput.Trim();RenpyNumericFinder.Number? value=null;
        var comparison=(RenpyNumericComparison)Math.Max(0,RenpyComparison);
        if((begin&&input.Length>0)||(!begin&&comparison==RenpyNumericComparison.Equal))
        {
            if(!RenpyNumericFinder.TryQuery(input,out var parsed)){RenpyHint="数值无效或精度超出范围；小数请使用小数点。初次查找可以留空。";return;}
            value=parsed;
        }
        if(!begin&&!_renpyNumericFinder.Active){RenpyHint="请先开始数值查找。";return;}
        _renpyDataBusy=true;RenderRenpyModificationState();
        try
        {
            await LoadRenpySnapshotAsync(game.ExePath,connection);
            if(!IsCurrentRenpyConnection(game.ExePath,connection))return;
            // Observe may have cleared the search because a load happened while
            // the snapshot was pending. Never silently start over on Narrow.
            if(!begin&&!_renpyNumericFinder.Active)return;
            if(_renpyDataMainMenu){RenpyHint="当前在主菜单，请进入游戏或读档后再次查找。";return;}
            RenpyFinderVisible=true;
            if(begin)_renpyNumericFinder.Begin(value);else _renpyNumericFinder.Narrow(comparison,value);
            RenpyChangedOnly=false;
            if(begin){RenpyScope=3;RenpySearch="";}
            FilterRenpyData();
            RenpyHint=_renpyNumericFinder.Count==0?"没有匹配项。点击“返回全部变量”查看其他数据，或清除查找重新开始。":
                "回到游戏改变数值，再选择变化条件并继续筛选。数值查找只读取数据，选中项目后才能应用修改。";
        }
        catch(Exception ex){if(IsCurrentRenpyConnection(game.ExePath,connection))RenpyHint=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{_renpyDataBusy=false;RenderRenpyModificationState();}
    }
}
