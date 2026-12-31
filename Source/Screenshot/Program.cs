namespace ScreenshotTranslationUiTester;

internal static class Program
{
    private static bool mainWindowShown;
    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            FusionPortableLayout.Initialize();
            if(args is [DefoldFontWorker.Switch]){Environment.ExitCode=DefoldFontWorker.Run();return;}
            if(args.Length>0&&args[0]==WolfSteamLaunch.Switch){Environment.ExitCode=WolfSteamLaunch.Run(args);return;}
            var cleanup=ArgumentValue(args,"--finish-game-component=");
            if(cleanup is not null)
            {
                try{AppDataPaths.Initialize(args);Environment.ExitCode=GameComponentSafety.Finish(cleanup);}
                catch(Exception ex){if(AppDataPaths.IsInitialized)AppLog.Write("component-recovery",ex.GetType().Name);Environment.ExitCode=1;}
                return;
            }
            DesktopStages.Start();
            args = FusionRuntime.Prepare(args);
            AppDataPaths.Initialize(args);
            UiLanguage.ReadStartupPreference();
            FusionRuntime.Initialize();
            Run(args);
        }
        catch(Exception ex)
        {
            // Preserve the real failure phase; message-loop errors are not data-root failures.
            if(AppDataPaths.IsInitialized)AppLog.Write(mainWindowShown?"ui":"startup",mainWindowShown?"Application runtime failed":"Application startup failed",ex);
            try{Console.Error.WriteLine(SafeDiagnosticOutput.ExceptionSummary(ex));}catch{}
            MessageBox.Show(FailureMessage(ex,mainWindowShown),BuildIdentity.ProductName,MessageBoxButtons.OK,MessageBoxIcon.Error);
            Environment.ExitCode=1;
        }
    }

    internal static string FailureMessage(Exception ex,bool afterMainWindowShown)
    {
        string prefix=afterMainWindowShown?"软件运行时发生错误，无法继续本次操作。":"软件未能启动。";
        string hint=afterMainWindowShown?"请重新打开软件；若再次出现，请提供本次操作步骤和 logs/ui.log。"
            :ex is UnauthorizedAccessException?"请检查提示所涉及文件或目录的读写权限。"
            :"请保留错误内容；若再次出现，请提供 logs/startup.log（若已生成）。";
        return UiLanguage.Text(prefix)+"\n"+UiLanguage.Text(SafeDiagnosticOutput.ExceptionSummary(ex))+"\n"+UiLanguage.Text(hint);
    }

    private static void Run(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            AppLog.Write("ui", "Unhandled UI exception", e.Exception);
            AppDialog.Show(null, "游戏 AI 截图翻译器",
                "程序遇到无法继续的界面错误。诊断已保存，程序将安全退出。",
                AppDialogKind.Error, e.Exception.ToString());
            Application.Exit();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Write("ui", "Unobserved task exception", e.Exception);
            e.SetObserved();
        };
        var diagnostics = CaptureFlashDiagnosticOptions.Parse(args);
        CaptureFlashDiagnosticLog.Start(diagnostics);
        using var instance=new SingleInstanceCoordinator();
        if(!instance.IsPrimary){instance.NotifyPrimary();return;}
        if(FusionPortableLayout.IncompatibleData(AppDataPaths.Root))throw new IOException(UiLanguage.Text(FusionPortableLayout.Incompatible));
        if(FusionPortableLayout.Enabled)WpfGameFolderProgress.Load();
        WindowsFormsSynchronizationContext.AutoInstall=false;
        using var main=new MainForm(null,diagnostics);
        main.Shown+=(_,_)=>mainWindowShown=true;
        _ = Task.Run(()=>
        {
            BorrowedGameComponents.PruneStartup();
            VisionaireLegacySession.Recover();
            try { ReviewBackupRetention.RunStartup(AppContext.BaseDirectory,AppDataPaths.Root); }
            catch(Exception e) when(DesktopActionErrors.Recoverable(e)) { AppLog.Write("translation","Review backup cleanup deferred.",e); }
        });
        instance.Start(()=>{if(!main.IsDisposed)main.BeginInvoke(new Action(main.RestoreFromExternalLaunch));});
        WpfWorkspace.Run(main);
    }

    private static string? ArgumentValue(IEnumerable<string> args, string prefix) =>
        args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
}
