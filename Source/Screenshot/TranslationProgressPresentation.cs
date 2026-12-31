namespace ScreenshotTranslationUiTester;

// A projection of observed facts, not a screen reader. Unknown rendering stays
// unknown even after every known source has a cached translation.
internal sealed record TranslationProgressPresentation(string Summary,string NextStep,string[] Details)
{
    private static string Preview(string source)
    {
        var text=string.Join(" ",source.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        var glyphs=new System.Globalization.StringInfo(text);
        return glyphs.LengthInTextElements<=64?text:glyphs.SubstringByTextElements(0,64)+"…";
    }

    private static string? Primary(EmbeddedTranslationQueueSnapshot s)
    {
        if(s.LoopActivity.Length>0)return UiLanguage.Text(s.LoopActivity);
        if(!FreeTranslationProfiles.IsFree(s.ProviderKind)&&(s.FailureCodes??[]).Contains("provider-authentication"))
            return UiLanguage.Text("翻译接口身份验证或权限失败。请到翻译方案的“编辑”中检查配置和账户权限，再开启翻译。");
        if(s.ReadFailure is {} issue)
            return UiLanguage.FormatTemplate("读取失败：{0}（{1}）。",Path.GetFileName(issue.Source),UiLanguage.Text(issue.Reason));
        if(FreeServiceTraffic.Shared.Status(s.ProviderKind) is {Length:>0} limit)return limit;
        if(s.CatalogRetryPending)return UiLanguage.Text("游戏文本目录读取暂未完成，将自动重试；当前文字继续处理。");
        if(s.CheckingRenpyCatalog&&s.CatalogStalled)return UiLanguage.Text("仍在等待文字目录，可查看翻译诊断。");
        if(s.CatalogReading&&s.RemoteCatalogScanning&&s.RemoteCatalogReceived==0&&s.RemoteCatalogScanWork>0)
            return UiLanguage.FormatTemplate("正在扫描游戏脚本，已处理 {0} 项，找到 {1} 条文字",s.RemoteCatalogScanWork.ToString("N0"),s.RemoteCatalogTotal.ToString("N0"));
        if(s.CheckingRenpyCatalog)
            return UiLanguage.FormatTemplate(s.RemoteCatalogScanning?"正在核对游戏端文字 {0}/{1}（仍在扫描）":"正在核对游戏端文字 {0}/{1}",s.RemoteCatalogReceived.ToString("N0"),s.RemoteCatalogTotal.ToString("N0"));
        if(s.CatalogReading)
            return UiLanguage.Text(s.CatalogStalled?"仍在等待文字目录，可查看翻译诊断。":"正在读取游戏文字");
        return null;
    }

    internal static string Overview(EmbeddedTranslationQueueSnapshot s)
    {
        // RuntimeOutsideDirectory is disjoint and deduplicated; runtime texts
        // already in the catalog must not be added again.
        if(Primary(s) is {} status)return status;
        int total=Math.Max(0,s.DirectoryTexts)+Math.Max(0,s.RuntimeOutsideDirectory);
        int done=Math.Clamp(s.DirectoryCachedTexts,0,Math.Max(0,s.DirectoryTexts))+Math.Clamp(s.RuntimeOutsideDirectoryCached,0,Math.Max(0,s.RuntimeOutsideDirectory));
        int remaining=Math.Max(0,total-done),active=Math.Max(0,s.ActiveRequests);
        if (s.Coverage is {} measured) remaining=measured.InPlay;
        int countedActive=Math.Min(remaining,active);
        int retry=Math.Min(remaining-countedActive,Math.Max(0,s.RetryScheduledTexts)+Math.Max(0,s.RetryStoppedTexts));
        var coverage=s.Coverage??new TranslationCoverage(total,done,0,remaining,0,0,0);
        string result=coverage.Known==0 && !TranslationProgressCapabilities.For(s.Adapter).Catalog
            ?UiLanguage.Text("等待游戏提供文字"):coverage.Summary;
        if(s.CurrentGameLocale.Length>0)
        {
            string gameLanguage=UiLanguage.Text(EmbeddedSourceLanguagePolicy.LanguageLabel(s.CurrentGameLocale));
            result+="\n"+UiLanguage.FormatTemplate(s.ConfiguredSourceExcluded?
                "正在翻译游戏当前语言（{0}）。原文语言设置未勾选它，屏幕上出现的文字仍会翻译。":"正在翻译游戏当前语言（{0}）。",gameLanguage);
        }
        if(coverage.Reasons.Length>0)result+="\n"+coverage.Reasons;
        if(s.EstimatedPreparationUsd is decimal price && s.ResourcePreparationPending>0)
            result+="\n"+UiLanguage.FormatTemplate("预计费用 {0} 美元",price.ToString("N2"));
        if(s.PendingBridgeEntries>0||s.NativeWritebackPending is >0||s.ActiveCachedWaitingBindings is >0)
            result+=UiLanguage.Text(" · 等待游戏应用译文");
        if(s.LiveActiveTexts is int live)
        {
            if(s.ScreenActive is int screen){
                int ahead=Math.Clamp(s.AheadActive,0,Math.Max(0,active-screen));
                result+="\n"+UiLanguage.FormatTemplate("正在翻译：当前画面 {0} 句，提前读 {1} 句，后台补译 {2} 句。",screen.ToString("N0"),ahead.ToString("N0"),Math.Max(0,active-screen-ahead).ToString("N0"));
            }
            else if(active>0||remaining>0)
                result+="\n"+UiLanguage.FormatTemplate("正在翻译：游玩时取到的文字 {0} 句，预读或后台文字 {1} 句。",live.ToString("N0"),(active-live).ToString("N0"));
            if(s.LocalModel is {Active:>0} local && (local.Waiting>0 || local.OldestSeconds>=5))
                result+="\n"+UiLanguage.FormatTemplate("本地服务正在处理 {0} 个请求，排队 {1} 个，最早的请求已等待 {2} 秒。",local.Active,local.Waiting,local.OldestSeconds);
            if(s.DirectoryTexts>0||s.RuntimeOutsideDirectory>0)
            {
                result+="\n"+UiLanguage.FormatTemplate("预读已译 {0}/{1}",s.DirectoryCachedTexts.ToString("N0"),s.DirectoryTexts.ToString("N0"));
                result+="\n"+UiLanguage.FormatTemplate("游玩时新发现 {0} 句，已译 {1} 句",s.RuntimeOutsideDirectory.ToString("N0"),s.RuntimeOutsideDirectoryCached.ToString("N0"));
            }
            if(s.CurrentDialogue is {Length:>0} dialogue)
                result+="\n"+UiLanguage.FormatTemplate("当前对话：{0}",Preview(dialogue));
            else if(s.WaitingForDialogue && TranslationProgressCapabilities.For(s.Adapter).Dialogue)
                result+="\n"+UiLanguage.Text("等待下一段对白");
            if(s.ActiveSample.Length>0)
                result+="\n"+UiLanguage.FormatTemplate(s.SampleLane=="screen"?"当前画面：{0}":s.SampleLane=="ahead"?"预读：{0}":"后台：{0}",Preview(s.ActiveSample));
        }
        else if(active>0||remaining>0)
            result+="\n"+UiLanguage.FormatTemplate("正在翻 {0} 句，还有 {1} 句排队。",countedActive.ToString("N0"),Math.Max(0,remaining-countedActive-retry).ToString("N0"));
        if(s.TerminologyPendingNames>0)result+=UiLanguage.Format($"\n统一名称待准备 {s.TerminologyPendingNames:N0} 项（人物、地点等）");
        if(s.TerminologyPendingNames>0&&s.TerminologyWarning.Length>0)result+="\n"+s.TerminologyWarning;
        var limits=new List<string>();
        if(s.RetryStoppedTexts>0)limits.Add(UiLanguage.Format($"暂未译成 {s.RetryStoppedTexts:N0} 条（可查看原因并重试）"));
        if(s.RetryScheduledTexts>0)limits.Add(UiLanguage.Format($"等待重试 {s.RetryScheduledTexts:N0} 条"));
        if(s.ReadOnlyTexts>0)
        {
            limits.Add(UiLanguage.Format($"暂不能原位显示 {s.ReadOnlyTexts:N0} 条（只能读取）"));
            limits.Add(UiLanguage.Text("已读取文字，游戏内替换尚未确认；可手动开启屏幕翻译"));
        }
        if(s.BlueprintWithoutTranslation>0)limits.Add(UiLanguage.FormatTemplate("另有 {0} 条蓝图文字尚无可用译文。",s.BlueprintWithoutTranslation.ToString("N0")));
        if(s.BlueprintWaitingForWidget>0)limits.Add(UiLanguage.FormatTemplate("有 {0} 条蓝图文字尚未在可替换的界面控件中确认。",s.BlueprintWaitingForWidget.ToString("N0")));
        if(s.FontBlockedBindings is >0 && GameFontRuntimeMessages.Coverage(s.FontStatus) is {} fontReason)limits.Add(fontReason);
        if(s.FontBlockedBindings is >0)limits.Add(UiLanguage.Format($"字体受限 {s.FontBlockedBindings:N0} 处"));
        if(s.CatalogIncomplete)limits.Add(s.CatalogIssueCount>0?UiLanguage.Format($"未完整读取 {s.CatalogIssueCount:N0} 处来源"):UiLanguage.Text("游玩时发现了扫描遗漏的原文。"));
        if(limits.Count>0)result+="\n"+string.Join(" · ",limits);
        if(s.FontDeferredComponents is >0)result+="\n"+UiLanguage.Format($"所选字体暂不能用于 {s.FontDeferredComponents} 处文字；继续使用当前翻译字体。");
        if(s.BridgePaused)result+=UiLanguage.Text("\n游戏文字更新暂缓，恢复后继续应用译文");
        return result;
    }
    internal static TranslationProgressPresentation Describe(EmbeddedTranslationQueueSnapshot s)
    {
        string[] reasons=(s.FailureCodes??[]).Select(TranslationAttemptStatus.Reason).Select(UiLanguage.Text).Distinct().ToArray();
        string summary,step;
        if(Primary(s) is {} primary){summary=primary;step="";}
        else if(s.RetryStoppedTexts>0)
        {summary=UiLanguage.Format($"{s.RetryStoppedTexts} 条未得到可用译文，自动重试已停止。");step=UiLanguage.Text("查看“翻译诊断”中的原因；处理后点击“重试失败”，或到“译文与术语”更正单条文字。");}
        else if(s.RetryScheduledTexts>0)
        {summary=UiLanguage.Format($"{s.RetryScheduledTexts} 条暂未翻译成功，正在等待自动重试。");step=reasons.Length>0?string.Join("；",reasons)+UiLanguage.Text("。已有译文继续保留。"):UiLanguage.Text("已有译文继续保留，可在“翻译诊断”查看详情。");}
        else if(s.FontBlockedBindings is >0)
        {summary=UiLanguage.Format($"{s.FontBlockedBindings} 处文字的字体暂不能显示译文。");step=UiLanguage.Text("重新翻译通常不能解决缺字。请保留当前画面并导出翻译状态报告。");}
        else if(s.BridgePaused)
        {summary=UiLanguage.Text("游戏内文字刷新暂未应答，后台翻译仍在继续。");step=UiLanguage.Text("返回游戏后会继续尝试应用译文；若长期没有恢复，请导出翻译状态报告。");}
        else if(s.ActiveRequests>0)
        {summary=UiLanguage.Format($"正在处理 {s.ActiveRequests} 条文字。");step=UiLanguage.Text("当前收到的文字优先处理，已有译文继续使用。");}
        else if(s.TerminologyPreparing)
        {summary=UiLanguage.Text("正在准备统一名称，当前对白继续翻译。");step=UiLanguage.Text("名称确定后相关自动译文会更新；可在“词语与名称”中查看或更正。");}
        else if(s.PendingBridgeEntries>0||s.NativeWritebackPending is >0||s.ActiveCachedWaitingBindings is >0)
        {summary=UiLanguage.Text("已有译文正在等待游戏应用。");step=UiLanguage.Text("先返回游戏查看文字；若仍保留原文，请导出翻译状态报告，无需清空译文。");}
        else if(s.RuntimeCapturedTexts==0&&s.ReadOnlyTexts==0)
        {summary=UiLanguage.Text("等待游戏提供文字");step="";}
        else if(s.RuntimeEligibleTexts==0&&s.ReadOnlyTexts>0)
        {summary=UiLanguage.Text("已读到文字，当前通道只能提供单独的译文。");step=UiLanguage.Text("可查看运行时译文窗口；这些文字尚不能在游戏原位置替换。");}
        else if(s.RuntimeEligibleTexts==0&&s.RuntimeExcludedTexts>0)
        {summary=UiLanguage.Text("收到的文字被当前原文语言设置筛选。");step=UiLanguage.Text("检查“翻译内容”中的原文语言；游戏混用多种语言时可选“自动识别”或“自选组合”。");}
        else if(s.RuntimeEligibleTexts>s.RuntimeCachedTexts||s.DirectoryTexts>s.DirectoryCachedTexts)
        {summary=UiLanguage.Text("已收到文字，正在排队准备译文。");step=UiLanguage.Text("当前文字优先处理，可在“翻译诊断”查看各阶段数量。");}
        else
        {summary=UiLanguage.Text("已为当前接入收到的可译文字准备译文。");step=UiLanguage.Text("实际显示以游戏画面为准。若同页仍有原文，请保留画面并导出翻译状态报告。");}
        string Number(int? value)=>value?.ToString()??UiLanguage.Text(TranslationProgressCapabilities.For(s.Adapter).DisplayReceipt?"游戏未提供此信息":"不支持");
        var details=new List<string>
        {
            UiLanguage.Format($"资源文字已读取：{s.CatalogDiscoveredTexts} 条；已进入预译：{s.DirectoryTexts} 条；已有译文 {s.DirectoryCachedTexts} 条。"),
            UiLanguage.Format($"运行中收到：{s.RuntimeCapturedTexts} 条；可译 {s.RuntimeEligibleTexts} 条；已有译文 {s.RuntimeCachedTexts} 条。"),
            UiLanguage.Format($"目录以外：{s.RuntimeOutsideDirectory} 条；已有译文 {s.RuntimeOutsideDirectoryCached} 条。"),
            UiLanguage.Format($"按语言设置保留：目录 {s.CatalogExcludedTexts} 条，运行中 {s.RuntimeExcludedTexts} 条；数值、变量或控制符 {s.RuntimeNonTextTexts} 条。"),
            UiLanguage.Format($"接口处理：{s.ActiveRequests} 条；等待重试 {s.RetryScheduledTexts} 条；停止重试 {s.RetryStoppedTexts} 条。"),
            UiLanguage.Format($"游戏缓存已接收：{s.BridgeStoredTexts} 条；等待缓存确认 {s.PendingBridgeEntries} 条。"),
            UiLanguage.Format($"当前控件取用译文：{Number(s.ActiveRenderedBindings)}；有缓存但待确认：{Number(s.ActiveCachedWaitingBindings)}。"),
            UiLanguage.Format($"游戏报告待更新控件：{Number(s.NativeWritebackPending)}；字体受阻控件：{Number(s.FontBlockedBindings)}。"),
            UiLanguage.Format($"累计文字更新：{Number(s.WritebacksConfirmed)}；累计写回失败：{Number(s.WritebacksFailed)}。（含重复刷新，不是接口请求次数。）")
        };
        if(s.ResourcePreparationPending>0)details.Add(UiLanguage.Format($"当前语言的游戏资源中还有 {s.ResourcePreparationPending:N0} 条可提前准备。点“离线预译”可查看原文，确认后才会调用所选接口。"));
        if(s.CatalogReading&&!s.CheckingRenpyCatalog)details.Add(UiLanguage.Text("文本目录仍在读取，当前数量可能继续增加。"));
        if(s.TerminologyPendingNames>0&&s.TerminologyWarning.Length>0)details.Add(s.TerminologyWarning);
        else if(s.TerminologyPendingNames>0)details.Add(UiLanguage.Format($"另有 {s.TerminologyPendingNames} 个已识别名称尚无统一译名；可到“词语与名称”查看。"));
        if(s.CatalogDeferredTexts>0)
            details.Add(s.CatalogLocaleUnconfirmed
                ?UiLanguage.Format($"另有 {s.CatalogDeferredTexts} 条资源文字已读取，但游戏尚未确认当前使用的语言；为避免翻译备用语言包，暂不整批预译。实际出现的文字会继续翻译。")
                :UiLanguage.Format($"另有 {s.CatalogDeferredTexts} 条资源文字尚未确认属于当前启用内容，暂不整批预译；实际出现的文字会继续翻译。"));
        if(s.CatalogRetryPending)details.Add(UiLanguage.Text("游戏文本目录读取暂未完成，将自动重试；当前文字继续处理。"));
        if(s.CatalogIncomplete)details.Add(s.CatalogIssueCount>0?UiLanguage.Format($"部分来源尚未完整读取（已记录 {s.CatalogIssueCount} 处限制或错误），运行时继续补译。"):UiLanguage.Text("游玩时发现了扫描遗漏的原文。"));
        if(s.ReadOnlyTexts>0)details.Add(UiLanguage.Format($"另有 {s.ReadOnlyTexts} 条只能读取、不能内嵌替换的文字。"));
        if(s.FontDeferredComponents is >0)details.Add(UiLanguage.Format($"所选字体暂不能用于 {s.FontDeferredComponents} 处文字；继续使用当前翻译字体。"));
        if(reasons.Length>0)details.Add(UiLanguage.Text("本次失败原因：")+string.Join("；",reasons)+"。");
        details.Add(UiLanguage.Text("以上数量仅描述本次接入收到的文字；没有收到的文字无法计数。缓存和控件回执不能代替画面验收。"));
        return new(summary,step,details.ToArray());
    }
}
