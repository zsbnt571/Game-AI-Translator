using System.Text.Json;
using System.Text.Json.Nodes;
using W = System.Windows;

namespace ScreenshotTranslationUiTester;

internal sealed record CompactRpgRow(string Key, string Name, int Value, int Minimum, int Maximum)
{
    public override string ToString() => Name;
}
internal sealed record CompactRpgPage(IGameDataConnection Connection, int Generation, int Total, CompactRpgRow[] Rows);
internal sealed record CompactConnectionState(bool Supported, GameDataSession? Session, bool Enabled, bool CanLaunch, bool Busy);

public sealed partial class MainForm
{
    private WpfCompactGameWindow? compactGameWindow;
    internal string[] CompactRecentSources(GameInfo game,ApiSettings settings)
        =>TranslationSessionFor(game)?.Translation?.RecentRuntimeSources(settings)??[];
    internal RpgTranslationSession? CompactTranslation(GameInfo game)=>TranslationSessionFor(game)?.Translation;
    internal Task CompactApplyView(GameInfo game,GameTranslationMix choice)=>ApplyTranslationView(game,choice);
    internal async Task CompactReturnToGame(GameInfo game)
    {
        if(!CompactCurrent(game))await OpenLibraryGameAsync(game.ExePath);
    }
    internal string CompactProfileLabel(GameInfo game,ApiSettings settings)=>string.Join(" · ",
        new[]{settings.TranslationEditionId.Length==0?_fusion?.Name(_fusion.GameProfileId(game.ExePath)):
                MixedGameTranslation.Find(game.ExePath,settings.TranslationEditionId).Name,
            settings.Model,UiLanguage.Text(UiTargetLanguageDisplay.DisplayFromCode(settings.TargetLanguage))}
            .Where(s=>!string.IsNullOrWhiteSpace(s)));

    private void OpenCompactGameWindow()
    {
        if (GameDetail.SelectionPending || _selectedGame is not {} game) return;
        if (compactGameWindow is {} existing)
        {
            if (SameGame(existing.Game.ExePath, game.ExePath)) { existing.WindowState=W.WindowState.Normal; existing.Activate(); return; }
            existing.Close();
        }
        var window=new WpfCompactGameWindow(this,game);
        compactGameWindow=window;
        var shell=WpfNativeWindow;
        void CloseWithShell(object? sender,EventArgs args) => window.Close();
        if(shell is not null) shell.Closed+=CloseWithShell;
        window.Closed+=(_,_)=>{
            if(shell is not null) shell.Closed-=CloseWithShell;
            if(ReferenceEquals(compactGameWindow,window)) compactGameWindow=null;
        };
        window.Show();
    }

    internal bool CompactCurrent(GameInfo game) => !IsDisposed && !Disposing && !GameDetail.SelectionPending && SameGame(_selectedGame?.ExePath,game.ExePath);
    private GameDataSession? CompactRpgSession(GameInfo game) => game.AdapterId=="web-rpg"
        ? (ModificationAuthorized(game) ? _embeddedTranslationSessions.GetValueOrDefault(game.ExePath) : null)
        : SelectedDataSession() is { Enabled:true } session ? session : null;

    internal CompactConnectionState CompactConnection(GameInfo game,bool supported)
    {
        if(!CompactCurrent(game)) return new(false,null,false,false,true);
        var session=game.AdapterId=="web-rpg" ? _embeddedTranslationSessions.GetValueOrDefault(game.ExePath) : SelectedDataSession();
        bool stopped=SameGame(_desktopGameState?.Game.ExePath,game.ExePath) && _desktopGameState?.Process==FusionGameProcessState.Stopped;
        return new(supported,session?.Connection.Connected==true?session:null,session?.Connection.Connected==true && ReferenceEquals(session,CompactRpgSession(game)),stopped&&!_gameActionRunning,_gameActionRunning || _commonModificationBusy.Contains(game.ExePath));
    }
    internal async Task CompactConnect(GameInfo game)
    {
        if(!CompactCurrent(game))return;
        if(game.AdapterId=="web-rpg"){await ToggleCommonModificationAsync();return;}
        var controller=nativeRpg??=new(this);
        var status=CompactConnection(game,true);
        if(status.Busy)return;
        if(status.Session is null) { if(status.CanLaunch)await LaunchRpgSessionAsync("modify"); }
        else { controller.Render();await controller.ToggleCompactConnection(); }
    }
    internal void CompactFullWorkspace(GameInfo game)
    {
        if(!CompactCurrent(game))return;
        SelectGameSessionSection(2);
        if(WpfNativeWindow is {} window){if(window.WindowState==W.WindowState.Minimized)window.WindowState=W.WindowState.Normal;window.Show();window.Activate();}
    }
    internal Task<CompactRpgPage?> CompactRows(GameInfo game,string scope,string query,int offset)
        =>(nativeRpg??=new(this)).ReadCompact(game,scope,query,offset);
    internal Task CompactWrite(GameInfo game,CompactRpgPage page,CompactRpgRow? row,int? value)
        =>(nativeRpg??=new(this)).WriteCompact(game,page,row,value);

    private sealed partial class NativeRpgController
    {
        internal Task ToggleCompactConnection()=>ToggleGameDataAsync();

        internal async Task<CompactRpgPage?> ReadCompact(GameInfo game,string scope,string query,int offset)
        {
            if(scope is not ("gold" or "items" or "movement")||!owner.CompactCurrent(game)||owner.CompactRpgSession(game) is not {} session||!session.Connection.Connected)return null;
            bool packaged=game.AdapterId=="web-rpg";
            var request=new JsonObject{["op"]=packaged?"compactSnapshot":"snapshot",["scope"]=scope,["query"]=query,["limit"]=50,["offset"]=offset};
            if(!packaged && query.Length>0)request["aliasKeys"]=new JsonArray(_dataAliases.Where(p=>p.Value.Contains(query,StringComparison.CurrentCultureIgnoreCase)).Take(200).Select(p=>(JsonNode?)JsonValue.Create(p.Key)).ToArray());
            JsonElement result=await session.Connection.RequestAsync(request);
            if(!owner.CompactCurrent(game)||!ReferenceEquals(owner.CompactRpgSession(game),session)||!session.Connection.Connected||!result.GetProperty("ready").GetBoolean())return null;
            var rows=result.GetProperty("rows").EnumerateArray().Where(r=>r.GetProperty("type").GetString()=="number").Select(r=>{
                var k=r.GetProperty("key").GetString()!;
                string name=r.GetProperty("name").GetString()??k;
                return new CompactRpgRow(k,packaged ? name : _dataAliases.GetValueOrDefault(k,name),r.GetProperty("value").GetInt32(),r.GetProperty("min").GetInt32(),r.GetProperty("max").GetInt32());
            }).ToArray();
            return new(session.Connection,result.GetProperty("generation").GetInt32(),result.GetProperty("total").GetInt32(),rows);
        }

        internal async Task WriteCompact(GameInfo game,CompactRpgPage page,CompactRpgRow? row,int? value)
        {
            if(row is not null && (!page.Rows.Contains(row)||value is null||value<row.Minimum||value>row.Maximum))throw new ArgumentOutOfRangeException(nameof(value));
            await _dataWriteGate.WaitAsync();
            try
            {
                if(!owner.CompactCurrent(game)||owner.CompactRpgSession(game) is not {} session||!ReferenceEquals(session.Connection,page.Connection)||!session.Connection.Connected)
                    throw new InvalidOperationException(UiLanguage.Text("游戏连接已变化，请刷新数据后再修改。"));
                bool packaged=game.AdapterId=="web-rpg";
                string operation=packaged ? (row is null?"compactUndo":"compactSet") : (row is null?"undo":"set");
                var op=new JsonObject{["op"]=operation,["generation"]=page.Generation};
                if(row is not null){op["key"]=row.Key;op["value"]=value;}
                _dataWriting=true;
                _dataSnapshots.Invalidate(session.Connection);
                await session.Connection.RequestAsync(op);
                if(!packaged && owner.CompactCurrent(game)&&ReferenceEquals(session,SelectedDataSession()))await RefreshGameDataAsync();
            }
            finally{_dataWriting=false;_dataWriteGate.Release();if(!IsDisposed)RenderGameModificationState();}
        }
    }
}
