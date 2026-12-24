using Avalonia;

namespace Layka.App;

internal static class Program
{
    internal static string? FailedUpdateVersion { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
#if BUNDLED_IMAGEMAGICK
        if (args is ["--check-image-codecs", var fixtures]) return ImageCodecSmoke.Run(fixtures);
#endif
        AiStorage.Initialize(Settings.Load());
        if (args is ["--siax-worker", "gpu" or "cpu"]) return SiaxWorker.Serve(args[1] == "gpu");
        if (args is ["--batch-cards", ..]) return Automation.CardBatch.RunCommand(args[1..]);
#if DEBUG
        if (args is ["--ai-setup-preview"])
        {
            Settings.Persist = false;
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
#endif
        if (args is not ["--mcp", ..] and not ["--exchange", ..] &&
            !args.Any(arg => arg.StartsWith("--veloapp-", StringComparison.Ordinal)))
            BuiltInModels.Initialize();
        var restartedByUpdater = false;
        var velopack = Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false)
            .OnRestarted(_ => restartedByUpdater = true);
        if (OperatingSystem.IsWindows())
            velopack.OnAfterInstallFastCallback(_ => WindowsProjectAssociation.Install())
                .OnAfterUpdateFastCallback(_ => { WindowsProjectAssociation.Install(); BuiltInModels.PreserveUpgradeBackup(); })
                .OnBeforeUninstallFastCallback(_ => WindowsProjectAssociation.Uninstall());
        velopack.Run();
        // The stdio bridge an MCP client launches: no window, just bytes carried to the running application.
        // With --launch it also starts the application when nothing answers.
        if (args is ["--mcp", ..]) return Mcp.McpBridge.RunAsync(Mcp.McpPipe.Name, launch: args.Contains("--launch")).GetAwaiter().GetResult();
        if (args is ["--exchange", ..]) return Mcp.McpBridge.RunAsync(Mcp.McpPipe.ExchangeName, launch: false).GetAwaiter().GetResult();
        if (DeltaUpdates.ForInstallation() is { } updater)
        {
            if (updater.UpdatePendingRestart is { } pending)
            {
                // The old version can be reopened by Velopack after a failed apply.
                // Only a later editor launch may consume the one offline retry.
                if (restartedByUpdater) FailedUpdateVersion = pending.Version.ToString();
                else if (updater.RetryOnLaunch(pending, args)) return 0;
            }
            else updater.CancelOfflineRetry();
        }
#if BUNDLED_IMAGEMAGICK
        IO.ImageMagick.Bundled = BundledImageMagick.TryLoad;
#endif
        try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally { Vision.LocalSelectionRuntime.Shutdown(); }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        // Win32 chooses a swap chain before App.Initialize. Reuse the same preferences at initialization.
        var startup = Settings.Load();
        var builder = AppBuilder.Configure(() => new App { StartupSettings = startup })
            .UsePlatformDetect().WithInterFont().LogToTrace();
        if (OperatingSystem.IsWindows() && startup.LowLatencyCanvas &&
            Environment.GetEnvironmentVariable("LAYKA_DISABLE_LOW_LATENCY") != "1")
            builder.With(new Win32PlatformOptions { CompositionMode = LowLatencyModes(IsRemoteSession) });
        return builder;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    internal static bool IsRemoteSession => OperatingSystem.IsWindows() && GetSystemMetrics(0x1000) != 0;

    // An RDP compositor can pace the swap chain at the slower remote display cadence.
    // Keep local DXGI and its normal fallbacks unchanged. Only the opt-in mode uses this.
    internal static Win32CompositionMode[] LowLatencyModes(bool remote) => remote
        ? [Win32CompositionMode.RedirectionSurface]
        : [Win32CompositionMode.LowLatencyDxgiSwapChain, Win32CompositionMode.WinUIComposition,
            Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface];
}
