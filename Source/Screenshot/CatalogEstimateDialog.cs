using W=System.Windows;
using C=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed record CatalogSelection(RecentGame Record,GameInfo? Game,ApiSettings? Settings,string Profile,string? Reason)
{
    internal CatalogEstimate? Estimate {get;init;}
}

internal sealed class CatalogEstimateDialog:NativeDialogWindow
{
    private readonly CancellationTokenSource cancellation=new();
    private readonly SemaphoreSlim resolving=new(2),pricing=new(2);
    private bool accepted,closed;
    internal Task<CatalogSelection>[] Selections {get;private set;}=[];

    internal CatalogEstimateDialog(RecentGame[] games,Func<RecentGame,CancellationToken,Task<CatalogSelection>> resolve):
        base("开始付费接口预译？",620,420)
    {
        var body=NativeDialogControls.Column(NativeDialogControls.Text(
            UiLanguage.FormatTemplate("将为 {0} 个游戏准备译文。接口可能收费，估算期间也可开始。",games.Length)));
        var rows=games.Select(game=>NativeDialogControls.Text(game.Name+" · "+UiLanguage.Text("正在估算"),localize:false)).ToArray();
        foreach(var row in rows)body.Children.Add(row);
        var confirm=NativeDialogControls.Button("确定",()=>{accepted=true;Finish(System.Windows.Forms.DialogResult.Yes);},true);
        Content=NativeDialogControls.Layout(body,NativeDialogControls.Row(ResultButton("取消",System.Windows.Forms.DialogResult.No),confirm));
        Loaded+=(_,_)=>Begin();
        Closed+=(_,_)=>{closed=true;if(!accepted)cancellation.Cancel();_ = ReleaseAfterWork();};

        void Begin()
        {
            if(Selections.Length!=0)return;
            Selections=games.Select((game,i)=>Process(game,rows[i])).ToArray();
        }
        async Task<CatalogSelection> Process(RecentGame record,C.TextBlock row)
        {
            // Give the dispatcher the first render, even if the resolver is synchronous.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            var token=cancellation.Token;
            await resolving.WaitAsync(token);
            CatalogSelection item;
            try{item=await resolve(record,token);}
            finally{resolving.Release();}
            token.ThrowIfCancellationRequested();
            if(item.Reason!=null){if(!closed)row.Text=record.Name+" · "+UiLanguage.Text(item.Reason);return item;}
            var estimate=new CatalogEstimate(item.Game!,item.Settings!,pricing,token,
                (g,s,t)=>CatalogTranslationPreparation.ReadCatalog(g,s,t));
            string prefix=record.Name+" · "+item.Settings!.Model+" → "+UiLanguage.Text(UiTargetLanguageDisplay.DisplayFromCode(item.Settings.TargetLanguage))+" · "+
                UiLanguage.Text(GameCapabilities.EmbeddedTranslation(item.Game!)?"可预译并翻译启动":"可预译与导出")+" · ";
            if(!closed)row.Text=prefix+UiLanguage.Text("正在估算");
            _ = ShowPrice(row,prefix,estimate);
            return item with{Estimate=estimate};
        }
    }
    private async Task ShowPrice(C.TextBlock row,string prefix,CatalogEstimate estimate)
    {
        try{var amount=await estimate.Amount;if(!closed)row.Text=prefix+CatalogEstimate.Display(amount);}
        catch(OperationCanceledException){}
    }
    private async Task ReleaseAfterWork()
    {
        try{await Task.WhenAll(Selections.Select(async t=>{var item=await t;if(item.Estimate!=null)await item.Estimate.Amount;}));}
        catch(OperationCanceledException){}
        finally{resolving.Dispose();pricing.Dispose();cancellation.Dispose();}
    }
}
