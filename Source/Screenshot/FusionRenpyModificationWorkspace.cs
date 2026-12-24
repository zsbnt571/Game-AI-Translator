using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private RenpyDataPresentation _renpyDataPresentation=new();
    private readonly HashSet<string> _renpyChangedNames=new(StringComparer.Ordinal);
    private int? _renpyDataGeneration;
    private readonly Dictionary<IGameDataConnection,string> _renpyDataBackups=new();
    private List<JsonElement> _renpyDataRows=new();
    private string? _renpyDataPath,_renpyDataSaveDirectory;
    private bool _renpyDataBusy;
    private readonly ModificationSnapshotCache _renpySnapshotsCache=new();
    private string _renpyDataState="ready",_renpyCgState="notRecognized";
    private bool _renpyDataTruncated,_renpySnapshotFailure,_renpyCgIncomplete;
    private int _renpyCgRows;
    private int _renpyUndoCount;
    private static readonly string[] RenpyScopes=["money","items","cg","variables","favorites","common"];

    private JsonElement? SelectedRenpyRow()=>NativeRenpy.Selected.Length==1?NativeRenpy.Selected[0].Source:null;
    private static string RenpyValue(JsonElement value)=>value.ValueKind switch{JsonValueKind.True=>"开启",JsonValueKind.False=>"关闭",JsonValueKind.Null=>"暂无记录",_=>value.ToString()};
    private void SelectRenpyData()
    {
SelectNativeRenpyData();    }
    private void FilterRenpyData()
    {
FilterNativeRenpyData();    }
    private void UpdateRenpyDataStatus()
    {
        if(SelectedScriptTranslationSession() is {Enabled:false,Connection.Connected:true}){RenpyStatus="已连接 · 修改关闭";return;}
        string group=RenpyScopes[Math.Max(0,RenpyScope)];
        bool filtered=RenpySearch.Trim().Length>0||RenpyChangedOnly||(_renpyNumericFinder.Active&&RenpyFinderVisible);
        int shown=RenpyVisibleCount;
        if(_renpySnapshotFailure){RenpyStatus="数据读取失败，请重试刷新。"+(_renpyDataRows.Count>0?" 当前仍显示上次读取的数据。":"");return;}
        if(_renpyDataGeneration is null){RenpyStatus="尚未读取游戏数据，请点击“刷新数据”。";return;}
        if(shown==0&&filtered)RenpyStatus="当前筛选没有匹配项。可清空搜索、关闭“只看变化”，或返回全部变量。";
        else if(shown==0&&group=="favorites")RenpyStatus="尚无常用项。选中变量后，在“备注与帮助”中加入常用。";
        else if(shown==0&&_renpyDataState=="saveNotLoaded"&&group is "money" or "items")RenpyStatus="尚未加载存档进度。开始游戏或读档后，再刷新金钱和物品。";
        else if(shown==0&&(group=="cg"||(_renpyDataState=="saveNotLoaded"&&group=="variables")))
        {
            RenpyStatus=_renpyCgState switch
            {
                "notLoaded"=>"画廊数据尚未加载。打开游戏画廊后刷新；进度变量需开始游戏或读档。",
                "unsupported"=>"已识别画廊，但部分解锁记录的数据结构暂不支持读取。",
                "failed"=>"画廊解锁记录读取失败，请重试刷新。",
                "ready"=>"当前没有可列出的画廊解锁记录。",
                _=>"尚未识别到可修改的画廊解锁记录；这不代表游戏没有画廊。"
            };
            if(group=="variables"&&_renpyDataState=="saveNotLoaded"&&_renpyCgState!="notLoaded")RenpyStatus+=" 存档进度尚未加载。";
        }
        else if(shown==0)RenpyStatus="当前分类没有可显示的数据。可切换“全部变量”查看，或在游戏状态改变后刷新。";
        else
        {
            RenpyStatus=$"已读取 {_renpyDataRows.Count} 项 · 当前显示 {shown} 项";
            if(_renpyDataState=="saveNotLoaded")RenpyStatus+=$" · 可查看 {_renpyCgRows} 项画廊记录，存档进度尚未加载";
            if(_renpyNumericFinder.Active&&RenpyFinderVisible)RenpyStatus+=" · 数值筛选中";
        }
        if(_renpyDataTruncated)RenpyStatus+=" · 数据较多，部分深层数据未展开";
        if(shown>0&&_renpyCgIncomplete&&group is "cg" or "variables")RenpyStatus+=" · 部分画廊数据未能读取";
    }
    private void RenderRenpyModificationState()
    {
RenderNativeRenpyState();    }
    private async Task RefreshRenpyDataAsync(bool preferCached=false)
    {
        if(_renpyDataBusy||SelectedScriptTranslationSession()?.Enabled!=true||_selectedGame is not {} game||SelectedScriptTranslationSession()?.Connection is not {Connected:true} connection)return;
        _renpyDataBusy=true;RenderRenpyModificationState();
        try{await LoadRenpySnapshotAsync(game.ExePath,connection,preferCached);}
        catch(Exception ex){if(IsCurrentRenpyConnection(game.ExePath,connection)){_renpySnapshotFailure=true;UpdateRenpyDataStatus();RenpyHint=SafeDiagnosticOutput.ExceptionSummary(ex);}SelectRenpyData();}
        finally{_renpyDataBusy=false;RenderRenpyModificationState();}
    }
    private async Task LoadRenpySnapshotAsync(string path,IGameDataConnection connection,bool preferCached=false)
    {
        if(!IsCurrentRenpyConnection(path,connection))return;
        var request=new JsonObject(){["op"]="dataSnapshot"};JsonElement result;bool revalidate=false;
        if(preferCached&&_renpySnapshotsCache.TryGet(path,connection,request,out result,out bool fresh))
        {
            revalidate=!fresh;
            if(ReferenceEquals(_renpyDataSnapshotConnection,connection)&&_renpyDataGeneration==result.GetProperty("generation").GetInt32())
            {if(revalidate)BeginInvoke(()=>{if(IsCurrentRenpyConnection(path,connection))_=RefreshRenpyDataAsync();});return;}
        }
        else result=await _renpySnapshotsCache.ReadAsync(path,connection,request);
        if(!IsCurrentRenpyConnection(path,connection))return;
        var rows=result.GetProperty("rows").EnumerateArray().Select(r=>r.Clone()).ToList();int generation=result.GetProperty("generation").GetInt32();
        _renpyChangedNames.Clear();
        if(_renpyDataGeneration==generation)
        {
            var previous=_renpyDataRows.ToDictionary(r=>r.GetProperty("name").GetString()!,r=>r.GetProperty("value").GetRawText(),StringComparer.Ordinal);
            foreach(var row in rows){string name=row.GetProperty("name").GetString()!;if(previous.TryGetValue(name,out string? old)&&old!=row.GetProperty("value").GetRawText())_renpyChangedNames.Add(name);}
        }
        _renpyDataGeneration=generation;_renpyDataRows=rows;_renpyDataSnapshotConnection=connection;
        _renpyDataMainMenu=result.GetProperty("mainMenu").GetBoolean();
        _renpySnapshotFailure=false;_renpyDataTruncated=result.GetProperty("truncated").GetBoolean();
        _renpyDataState=result.TryGetProperty("dataState",out var dataState)?dataState.GetString()??"ready":_renpyDataMainMenu?"saveNotLoaded":"ready";
        _renpyCgRows=result.TryGetProperty("cgRows",out var cgRows)?cgRows.GetInt32():rows.Count(r=>r.GetProperty("group").GetString()=="cg");
        _renpyCgState=result.TryGetProperty("cgState",out var cgState)?cgState.GetString()??"notRecognized":_renpyCgRows>0?"ready":"notRecognized";
        _renpyCgIncomplete=result.TryGetProperty("cgDiagnostics",out var cgDiagnostics)&&cgDiagnostics.ValueKind==JsonValueKind.Array&&cgDiagnostics.GetArrayLength()>0;
        string finderReset=_renpyNumericFinder.Observe(connection,generation,_renpyDataMainMenu,result.GetProperty("truncated").GetBoolean(),rows);
        if(finderReset.Length>0)RenpyFinderStatus=finderReset;
        _renpyDataSaveDirectory=result.GetProperty("savedir").GetString();_renpyUndoCount=result.GetProperty("undo").GetInt32();
        try{if(SelectedScriptTranslationSession() is {} session)EnsureRenpyDataNames(path,session,_fusion!.GameSettings(_appliedDesktopSettings,path));}catch(InvalidOperationException){}
        FilterRenpyData();
        if(RenpyChangedOnly)RenpyHint="只列出与上次刷新相比已改变的值；首次读取或读档后的第一次刷新用于建立比较基准。";
        UpdateRenpyDataStatus();
        if(revalidate)BeginInvoke(()=>{if(IsCurrentRenpyConnection(path,connection))_=RefreshRenpyDataAsync();});
    }
    private async Task ToggleRenpyModificationAsync()
    {
        if(_renpyDataBusy||_selectedGame is not {} game||SelectedScriptTranslationSession() is not {Connection.Connected:true} state)return;
        var connection=state.Connection;bool enable=!state.Enabled;
        _renpyDataBusy=true;RenderRenpyModificationState();
        try
        {
            if(!enable){state.Enabled=false;await RevokeModificationSpeedAsync(game);}
            _renpySnapshotsCache.Invalidate(connection);
            var result=await connection.RequestAsync(new(){["op"]=enable?"dataEnable":"dataDisable"});
            state.Enabled=enable&&result.GetProperty("enabled").GetBoolean();
            if(!SameGame(_selectedGame?.ExePath,game.ExePath)||!ReferenceEquals(SelectedScriptTranslationSession(),state))return;
            _renpyDataSnapshotConnection=null;_renpyDataGeneration=null;_renpyUndoCount=0;_renpyDataRows.Clear();_renpyChangedNames.Clear();
            ClearNativeRenpyRows();
            ClearRenpyNumericSession("");SelectRenpyData();
            RenpyStatus=state.Enabled?"修改已开启 · 翻译可独立开关":"已连接 · 修改关闭";
            RenpyHint="";
            if(state.Enabled)await LoadRenpySnapshotAsync(game.ExePath,connection);
        }
        catch(Exception ex)
        {
            if(SameGame(_selectedGame?.ExePath,game.ExePath)&&ReferenceEquals(SelectedScriptTranslationSession(),state))RenpyHint=SafeDiagnosticOutput.ExceptionSummary(ex);
        }
        finally{_renpyDataBusy=false;RenderRenpyModificationState();}
    }
    private Task WriteRenpyDataAsync(bool undo)=>WriteRenpyCapturedAsync(undo,SelectedRenpyRow(),RenpyBoolean,RenpyInput,_renpyDataSnapshotConnection);
    private async Task WriteRenpyCapturedAsync(bool undo,JsonElement? row,bool boolean,string input,IGameDataConnection? expected)
    {
        if(_renpyDataBusy||SelectedScriptTranslationSession()?.Enabled!=true||_selectedGame is not {} game||SelectedScriptTranslationSession()?.Connection is not {Connected:true} connection)return;
        if(!SameGame(_renpyDataPath,game.ExePath)||!ReferenceEquals(_renpyDataSnapshotConnection,connection)){RenderRenpyModificationState();RenpyHint="游戏连接已变化，请刷新数据后再修改。";return;}
        if(!ReferenceEquals(connection,expected)||!undo&&row is null)return;
        if(!undo&&((row!.Value.GetProperty("kind").GetString()=="bool"&&row.Value.GetProperty("value").ValueKind==(boolean?JsonValueKind.True:JsonValueKind.False))||(row.Value.GetProperty("kind").GetString()!="bool"&&row.Value.GetProperty("value").ToString()==input.Trim())))return;
        JsonObject request=new(){["op"]=undo?"dataUndo":"dataSet"};
        try
        {
            if(!undo)
            {
                request["entry"]=row!.Value.GetProperty("id").GetString();string kind=row.Value.GetProperty("kind").GetString()!;
                request["value"]=kind=="bool"?JsonValue.Create(boolean):kind=="int"?JsonValue.Create(long.Parse(input,CultureInfo.InvariantCulture)):JsonValue.Create(double.Parse(input,CultureInfo.InvariantCulture));
            }
            _renpyDataBusy=true;RenderRenpyModificationState();
            if(!_renpyDataBackups.ContainsKey(connection))
            {
                if(string.IsNullOrWhiteSpace(_renpyDataSaveDirectory))throw new IOException("请先刷新数据。");
                string savedir=_renpyDataSaveDirectory;
                string backup=Path.Combine(GameRelocation.For(game.ExePath,p=>Path.Combine(RenpyGameAdapter.Storage(p),"save-backups")),DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
                await Task.Run(()=>BackupRenpySaveLocations(game.ExePath,savedir,backup));_renpyDataBackups[connection]=backup;
            }
            if(!IsCurrentRenpyConnection(game.ExePath,connection)||!ReferenceEquals(_renpyDataSnapshotConnection,connection))return;
            _renpySnapshotsCache.Invalidate(connection);
            await connection.RequestAsync(request);
            if(!IsCurrentRenpyConnection(game.ExePath,connection))return;
            RenpyHint=undo?"已撤销上次修改。":row!.Value.GetProperty("group").GetString()=="cg"?"解锁记录已更新；重新打开画廊查看。游戏若另有解锁条件，以画廊实际状态为准。":"已修改当前进度，请在游戏中存档。";
            await LoadRenpySnapshotAsync(game.ExePath,connection);
        }
        catch(Exception ex){if(IsCurrentRenpyConnection(game.ExePath,connection))RenpyHint=ex is FormatException or OverflowException?"请输入有效数字；整数项不能填写小数。":SafeDiagnosticOutput.ExceptionSummary(ex);SelectRenpyData();}
        finally{_renpyDataBusy=false;RenderRenpyModificationState();}
    }
    internal static void BackupRenpySaves(string savedir,string target)
    {
        savedir=Path.GetFullPath(savedir);if(Path.GetPathRoot(savedir)==savedir)throw new IOException("存档路径无效。");
        for(string? p=savedir;p is not null;p=Path.GetDirectoryName(p))if(Directory.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("存档目录包含链接，未修改。");
        Directory.CreateDirectory(target);
        if(Directory.Exists(savedir))
        {
            var pending=new Stack<string>();pending.Push(savedir);
            while(pending.Count>0)foreach(string item in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                var attributes=File.GetAttributes(item);if((attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("存档文件包含链接，未修改。");
                if((attributes&FileAttributes.Directory)!=0){pending.Push(item);continue;}
                string destination=Path.Combine(target,Path.GetRelativePath(savedir,item));Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(item,destination,false);
            }
        }
        TranslationStorage.WriteBytes(Path.Combine(target,"fusion-backup-info.json"),JsonSerializer.SerializeToUtf8Bytes(new{source=savedir,createdUtc=DateTime.UtcNow}));
    }
}


