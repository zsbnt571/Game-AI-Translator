namespace ScreenshotTranslationUiTester;

internal static class CatalogDiagnostics182
{
    internal sealed record Finding(string State,string Explanation,string Next,ExperimentalRpgCatalog.Entry[] Origins,string[] ReadProblems);
    internal static Finding Inspect(GameInfo game,ApiSettings settings,ExperimentalRpgCatalog.Result catalog,
        IReadOnlyDictionary<string,string> cached,string source,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var entries=catalog.Entries.Where(e=>e.Text==source).ToArray();
        var issues=catalog.SourceCatalog?.Report?.Issues??[];
        string[] problems=issues.Where(i=>i.Kind!=CatalogIssueKind.Skipped).Select(i=>i.Source+"："+i.Reason).ToArray();
        Finding Result(string state,string explanation,string next)=>new(state,explanation,next,entries,problems);
        if(entries.Length==0)
        {
            var branches=catalog.SourceCatalog?.LanguageBranches.Where(b=>b.Source==source).ToArray()??[];
            if(branches.Length>0)return Result("语言分支未选中","文字只在其他语言资源分支中找到；尚无当前游戏语言证据。","核对原文语言和资源来源，不要把译文列当成原文发送。");
            return Result("未在本次目录找到",catalog.Complete?"已支持字段中没有这个精确原句；不代表游戏没有它，也可能由运行时拼接。":"扫描未完成或存在未支持资源，尚不能确定文字缺失的原因。","先继续读取；仍缺失时结合运行时取词记录核对，保留原句、场景和来源。");
        }
        if(catalog.SourceCatalog?.SkippedSourceTexts?.Contains(source)==true)
            return Result("已提取，已过滤样例","读取器记录了此字段，但它属于已识别的占位样例。","查看具体文件和字段；若游戏实际显示它，需要运行时显示证据。");
        var store=TranslationWorkspaceStore.For(game.ExePath,settings);var issue=store.Issues().LastOrDefault(i=>i.Source==source);
        bool available=cached.TryGetValue(source,out var translation)&&TranslationWorkspaceStore.Valid(source,translation,CatalogTranslationPreparation.Syntax(game.Engine));
        if(available)
        {
            if(ScenarioFilePatch.Hint(game) is {} hint)
                return Result("已有译文；显示结果待核对","本地存在合格译文。仅凭缓存无法判断对应场景是否已取词、完成回填或正确显示。",hint);
            if(!GameCapabilities.EmbeddedTranslation(game)&&(OfflineResourceCatalog181.Supports(game)||BenxStoryCatalog180.Supports(game)||
                game.Engine=="GameMaker"||VisionaireCatalog183.Supports(game)))
                return Result("已有译文；游戏内回填未接入","译文已保存，可以导出记录。当前接入只能读取、预译与导出，不能据此声称游戏已经显示译文。","使用记录导出；游戏内替换需后续引擎适配。");
            return Result("已有译文；显示结果待核对","本地存在合格译文。仅凭缓存无法判断对应场景是否已取词、完成回填或正确显示。","翻译启动后检查当前原句的连接、回填和字体诊断。");
        }
        if(issue is not null)return Result("翻译失败 / 待处理",UiLanguage.Format($"{UiLanguage.Text(issue.Reason)} · {issue.Code} · 已尝试 {issue.Attempts} 次"), "先检查翻译方案和失败记录；明确点击补译或预译任务重试。");
        if(!CatalogTranslationPreparation.Sources(catalog,settings,token).Contains(source,StringComparer.Ordinal))
            return Result("已提取，未纳入本方案预译","当前语言、资源分支或控制符策略排除了此原句；这是读取后的选择，不是未读到。","核对原文语言、并行语言列和占位符，调整正确方案后重新检查。");
        return Result("已提取，尚无合格译文","此原句在本方案可预译范围内，尚未发现可用译文。","可加入预译队列；仅仅读取不会自动调用翻译接口。");
    }
}

internal sealed class NativeCatalogDiagnostics182:NativeDialogWindow
{
    internal NativeCatalogDiagnostics182(GameInfo game,ApiSettings settings,ExperimentalRpgCatalog.Result catalog,IReadOnlyDictionary<string,string> cached,string initial=""):base("漏词诊断 · "+game.Name,900,720)
    {
        var source=NativeDialogControls.Input(initial,true);source.Height=110;
        var output=NativeDialogControls.Input(UiLanguage.Text("粘贴游戏中未翻译的完整原句，或从文本列表中选择后打开“翻译诊断”。"),true,true);
        var button=NativeDialogControls.Button("检查这句",()=>{});
        WpfUiLanguage.Property(button,System.Windows.Controls.ContentControl.ContentProperty,"检查这句");
        System.Windows.Automation.AutomationProperties.SetAutomationId(button,"DiagnoseText182");
        Content=NativeDialogControls.Layout(output,NativeDialogControls.Column(NativeDialogControls.Text("原文（精确匹配，保留变量和换行）"),source,button),false);
        async Task Check()
        {
            button.IsEnabled=false;string query=source.Text;
            try
            {
                var result=await Task.Run(()=>CatalogDiagnostics182.Inspect(game,settings,catalog,cached,query));if(IsDisposed)return;
                string origins=result.Origins.Length==0?UiLanguage.Text("尚无精确来源"):string.Join("\n",result.Origins.Take(50).Select(e=>e.File+" · "+e.Location+" · "+UiLanguage.Text(e.Kind)));
                string problems=string.Join("\n",result.ReadProblems.Take(30).Select(UiLanguage.Text));
                output.Text=UiLanguage.Format($"{UiLanguage.Text(result.State)}\n\n{UiLanguage.Text(result.Explanation)}\n\n下一步：{UiLanguage.Text(result.Next)}\n\n来源：\n{origins}\n\n读取问题：{result.ReadProblems.Length} 处\n{problems}");
            }
            catch(Exception e){if(!IsDisposed)output.Text=UiOperationText.Error(e);}
            finally{if(!IsDisposed)button.IsEnabled=true;}
        }
        button.Click+=async(_,_)=>await Check();Loaded+=async(_,_)=>{if(initial.Length>0)await Check();};
    }
}
