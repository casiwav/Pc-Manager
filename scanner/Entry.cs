using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner;

internal static class Entry
{
    private const uint AttachParentProcess = unchecked((uint)-1);
    private static int _handlingFatal;
    internal static bool StartInTray { get; private set; }
    internal static SystemTools.SingleInstanceGuard? ActiveSingleInstance { get; private set; }

    internal static string CrashLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FOSHEPTIC",
        "crash.log");

    [STAThread]
    private static int Main(string[] args)
    {
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            WriteCrashLog("TaskScheduler.UnobservedTaskException", eventArgs.Exception);
            eventArgs.SetObserved();
        };

        if (args is { Length: > 0 })
        {
            // Used by the installer and uninstaller.
            if (HasSwitch(args, ExitSwitch))
                return SystemTools.SingleInstanceGuard.RequestRunningInstanceExit(TimeSpan.FromSeconds(20)) ? 0 : 3;
            if (HasSwitch(args, UndoCountSwitch))
                return UndoCount(new SystemTools.UndoCenterService());
            if (HasSwitch(args, UndoSettingsSwitch))
                return UndoSettings(new SystemTools.UndoCenterService());
            if (HasSwitch(args, RegisterAutoStartSwitch))
                return RegisterAutoStart(new AppSettings(), () => SystemTools.WindowsAutoStartService.SetEnabledDetailed(true).Success);

            if (SystemTools.WindowsAutoStartService.HasTrayArgument(args))
            {
                StartInTray = true;
            }
            else
            {
                TryAttachParentConsole();
                return RunCliAsync(args, Console.Out, Console.Error).GetAwaiter().GetResult();
            }
        }

        var guard = new SystemTools.SingleInstanceGuard();
        if (!guard.IsPrimaryInstance)
        {
            _ = guard.TrySignalPrimaryInstance();
            guard.Dispose();
            return 0;
        }

        ActiveSingleInstance = guard;
        App? app = null;

        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            var ex = eventArgs.ExceptionObject as Exception;
            WriteCrashLog("AppDomain.UnhandledException", ex);
            if (eventArgs.IsTerminating)
                SystemTools.GpuFanControlService.RestoreAllOverrides();

            if (app is null || Interlocked.Exchange(ref _handlingFatal, 1) != 0)
                return;

            try
            {
                if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
                    return;

                app.Dispatcher.Invoke(() =>
                {
                    HandleFatalOnUiThread(app, ex);
                });
            }
            catch
            {
                // Best-effort fatal notification on UI thread.
            }
        };

        try
        {
            app = new App();
            app.DispatcherUnhandledException += (_, eventArgs) =>
            {
                WriteCrashLog("DispatcherUnhandledException", eventArgs.Exception);

                if (Interlocked.Exchange(ref _handlingFatal, 1) != 0)
                {
                    SystemTools.GpuFanControlService.RestoreAllOverrides();
                    eventArgs.Handled = true;
                    app.Shutdown(3);
                    return;
                }

                eventArgs.Handled = true;
                HandleFatalOnUiThread(app, eventArgs.Exception);
            };

            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            WriteCrashLog("Startup.Exception", ex);
            SystemTools.GpuFanControlService.RestoreAllOverrides();
            ShowFatalMessageBox(ex);
            return 3;
        }
        finally
        {
            ActiveSingleInstance?.Dispose();
            ActiveSingleInstance = null;
        }
    }

    internal static async Task<int> RunCliAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<LocalScanStore?, CancellationToken, Task<StoredScanRecord>>? scanExecutor = null,
        LocalScanStore? store = null,
        BaselineManager? baselineManager = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        var showHelp = false;
        var runScan = false;
        var diffBaseline = false;
        var redact = false;
        var saveBaseline = false;
        string? exportJsonPath = null;
        string? exportHtmlPath = null;
        string? exportMdPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--help":
                case "-h":
                case "/?":
                    showHelp = true;
                    break;
                case "--scan":
                    runScan = true;
                    break;
                case "--diff-baseline":
                    diffBaseline = true;
                    break;
                case "--redact":
                    redact = true;
                    break;
                case "--save-baseline":
                    saveBaseline = true;
                    break;
                case "--export-json":
                case "--export-html":
                case "--export-md":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        stderr.WriteLine($"Error: {arg.ToLowerInvariant()} requires an output file path.");
                        return 3;
                    }
                    var path = args[++i];
                    if (arg.Equals("--export-json", StringComparison.OrdinalIgnoreCase)) exportJsonPath = path;
                    else if (arg.Equals("--export-html", StringComparison.OrdinalIgnoreCase)) exportHtmlPath = path;
                    else exportMdPath = path;
                    break;
                default:
                    stderr.WriteLine($"Error: Unknown argument '{arg}'. Run with --help for usage.");
                    return 3;
            }
        }

        if (showHelp)
        {
            PrintCliHelp(stdout);
            return 0;
        }

        if (!runScan && !diffBaseline && !saveBaseline && exportJsonPath is null && exportHtmlPath is null && exportMdPath is null)
        {
            stderr.WriteLine("Error: Specify --scan, --diff-baseline, --save-baseline, an --export option, or --help.");
            return 3;
        }

        try
        {
            var targetStore = store ?? new LocalScanStore();
            var baselineMgr = baselineManager ?? new BaselineManager();
            StoredScanRecord? record = null;

            // Read the baseline before the scan, so a damaged file is reported at once.
            var baseline = diffBaseline ? baselineMgr.LoadBaseline() : null;
            if (diffBaseline && baseline is null && baselineMgr.Exists())
            {
                stderr.WriteLine(UiText.Pick(
                    $"Hata: Referans (baseline) dosyası bozuk veya okunamıyor: {baselineMgr.BaselinePath}",
                    $"Error: The baseline file is damaged or cannot be read: {baselineMgr.BaselinePath}"));
                return 3;
            }

            if (runScan)
            {
                stdout.WriteLine("Fosheptic Headless Scan starting...");
                var executor = scanExecutor ?? ((s, ct) => ScanRunner.RunAsync(null, ct, s));
                record = await executor(targetStore, token);
            }
            else
            {
                var latest = targetStore.ListSummaries().FirstOrDefault();
                if (latest is not null)
                    record = targetStore.Load(latest.Id);
            }

            if (record is null)
            {
                stderr.WriteLine("Error: No scan record available.");
                return 3;
            }

            var triage = SmartTriage.Evaluate(record.Report, record.Analysis);
            // Decided by the current triage, so files allowed by the user no longer count.
            var hasSuspicious = triage.SuspiciousFindings.Count > 0 || triage.VerdictKey is "review" or "action";

            if (runScan)
            {
                stdout.WriteLine($"Scan ID     : {record.Id}");
                stdout.WriteLine($"Verdict     : {triage.VerdictLabel} ({triage.RiskScore}/100)");
                stdout.WriteLine($"Evidence    : {record.EvidenceCount} items | Collectors: {record.AssessedCollectors}/{record.TotalCollectors}");
                stdout.WriteLine($"Breakdown   : OS={triage.WindowsOsCount}, Trusted={triage.TrustedThirdPartyCount}, Unsigned={triage.UnsignedSoftwareCount}, NotChecked={triage.NotCheckedCount}, Utilities={triage.SystemUtilityCount}, Suspicious={triage.SuspiciousCount}");
                stdout.WriteLine($"Summary     : {(redact ? PiiRedactor.Redact(triage.VerdictSummary) : triage.VerdictSummary)}");
            }

            if (exportJsonPath is not null)
            {
                if (redact)
                    ReportExporter.ExportRedactedJson(record, exportJsonPath);
                else
                    ReportExporter.ExportJsonToFile(record, exportJsonPath);

                stdout.WriteLine($"Exported {(redact ? "PII-redacted " : "")}JSON: {exportJsonPath}");
            }

            if (exportHtmlPath is not null)
            {
                ReportExporter.ExportHtmlToFile(record, exportHtmlPath, UiText.Lang, redact);
                stdout.WriteLine($"Exported {(redact ? "PII-redacted " : "")}HTML: {exportHtmlPath}");
            }

            if (exportMdPath is not null)
            {
                ReportExporter.ExportMarkdownToFile(record, exportMdPath, UiText.Lang, redact);
                stdout.WriteLine($"Exported {(redact ? "PII-redacted " : "")}Markdown: {exportMdPath}");
            }

            if (diffBaseline)
            {
                if (baseline is null)
                {
                    if (!runScan)
                    {
                        stderr.WriteLine($"Error: Golden baseline not found at '{baselineMgr.BaselinePath}'.");
                        return 3;
                    }
                    stdout.WriteLine($"Baseline    : Not found at {baselineMgr.BaselinePath} (diff skipped).");
                }
                else
                {
                    var diff = BaselineManager.CompareWithBaseline(baseline, record.Report);
                    stdout.WriteLine(
                        $"BaselineDiff: Added={diff.AddedItems.Count}, Removed={diff.RemovedItems.Count}, Changed={diff.ChangedItems.Count}, NewSuspicious={diff.NewSuspiciousCount}, NewStartupOrDriver={diff.NewStartupOrDriverCount}");
                    if (diff.NewSuspiciousCount > 0)
                        hasSuspicious = true;
                }
            }

            if (saveBaseline)
            {
                baselineMgr.SaveBaseline(record.Report);
                stdout.WriteLine($"Baseline    : Saved to {baselineMgr.BaselinePath}");
            }

            return hasSuspicious ? 2 : triage.VerdictKey == "incomplete" ? 4 : 0;
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("Error: Scan cancelled.");
            return 3;
        }
        catch (Exception ex)
        {
            WriteCrashLog("CLI.Exception", ex);
            stderr.WriteLine($"Error: {ex.Message}");
            return 3;
        }
    }

    private static void PrintCliHelp(TextWriter stdout)
    {
        stdout.WriteLine("Fosheptic — Windows System Scanner & Diagnostics Suite");
        stdout.WriteLine();
        stdout.WriteLine("Usage:");
        stdout.WriteLine("  FOSHEPTIC.exe                       Launch WPF Studio GUI");
        stdout.WriteLine("  FOSHEPTIC.exe --tray                Launch minimized directly into Windows System Tray");
        stdout.WriteLine("  FOSHEPTIC.exe [options]             Run in headless CLI mode");
        stdout.WriteLine();
        stdout.WriteLine("Options:");
        stdout.WriteLine("  --help                              Show this help message and exit (0)");
        stdout.WriteLine("  --scan                              Run full local system scan without opening GUI");
        stdout.WriteLine("  --export-json <path>                Write scan report JSON to <path>");
        stdout.WriteLine("  --export-html <path>                Write an HTML report to <path>");
        stdout.WriteLine("  --export-md <path>                  Write a Markdown report to <path>");
        stdout.WriteLine("  --redact                            Mask username, hostname, user paths, private IP/MAC in exports");
        stdout.WriteLine("  --diff-baseline                     Compare scan against saved golden baseline");
        stdout.WriteLine("  --save-baseline                     Save this scan (or the latest one) as the baseline");
        stdout.WriteLine();
        stdout.WriteLine("Exit Codes:");
        stdout.WriteLine(UiText.Pick("  0 = Temiz / başarılı", "  0 = Clean / Success"));
        stdout.WriteLine(UiText.Pick("  2 = Şüpheli bulgu var veya inceleme gerekli", "  2 = Suspicious findings, or something needs review"));
        stdout.WriteLine(UiText.Pick("  3 = Hata veya geçersiz argüman", "  3 = Error or invalid arguments"));
        stdout.WriteLine(UiText.Pick("  4 = Eksik tarama: temel kontroller tamamlanamadı", "  4 = Incomplete scan: core checks did not finish"));
    }

    private static void TryAttachParentConsole()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            if (!Console.IsOutputRedirected || !Console.IsErrorRedirected)
                _ = AttachConsole(AttachParentProcess);
        }
        catch
        {
            // Ignore when parent has no console window.
        }
    }

    private static void HandleFatalOnUiThread(App app, Exception? ex)
    {
        try
        {
            if (app.MainWindow is ScanWindow window)
            {
                var message = UiText.Pick(
                    "Beklenmeyen bir hata oluştu. Lütfen yeniden deneyin.",
                    "An unexpected error occurred. Please try again.");
                if (window.IsVisible)
                {
                    Interlocked.Exchange(ref _handlingFatal, 0);
                    window.ReportFatalFailure(message);
                    return;
                }
                // Hidden in the tray: the error is already logged, notify and keep running.
                if (window.TryReportTrayFailure(message))
                {
                    Interlocked.Exchange(ref _handlingFatal, 0);
                    return;
                }
            }
        }
        catch (Exception reportEx)
        {
            WriteCrashLog("ReportFatalFailure.Exception", reportEx);
        }

        SystemTools.GpuFanControlService.RestoreAllOverrides();
        ShowFatalMessageBox(ex);
        try
        {
            app.Shutdown(3);
        }
        catch
        {
            Environment.Exit(3);
        }
    }

    private static void ShowFatalMessageBox(Exception? ex)
    {
        try
        {
            var detail = ex is null ? "Unknown startup failure." : $"{ex.GetType().Name}: {ex.Message}";
            MessageBox.Show(
                $"FOSHEPTIC başlatılamadı / failed to start.\n\n{detail}\n\nLog: {CrashLogPath}",
                "FOSHEPTIC — Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Ignore if UI subsystem cannot display dialogs.
        }
    }

    internal const string ExitSwitch = "--exit";
    internal const string RegisterAutoStartSwitch = "--register-autostart";
    internal const string UndoCountSwitch = "--undo-count";
    internal const string UndoSettingsSwitch = "--undo-settings";
    internal const long MaxCrashLogBytes = 1024 * 1024;

    internal static bool HasSwitch(string[] args, string name) =>
        args.Any(a => string.Equals(a?.Trim(), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The number of Windows settings the uninstaller can put back, as the exit code (0 to 200).</summary>
    internal static int UndoCount(SystemTools.UndoCenterService undo)
    {
        try { return Math.Min(undo.ListForUninstall().Count, 200); }
        catch (Exception ex)
        {
            WriteCrashLog("UndoCount.Exception", ex);
            return 0;
        }
    }

    /// <summary>Puts the settings back before the app is removed. 0: all of them, 3: some are still changed.</summary>
    internal static int UndoSettings(SystemTools.UndoCenterService undo)
    {
        try
        {
            var result = undo.UndoForUninstall();
            if (result.Failed.Count == 0) return 0;
            WriteCrashLog("UndoSettings.Failed: " + string.Join(" | ", result.Failed), null);
            return 3;
        }
        catch (Exception ex)
        {
            WriteCrashLog("UndoSettings.Exception", ex);
            return 3;
        }
    }

    /// <summary>First install with "start with Windows" ticked: save the choice and create the task.</summary>
    internal static int RegisterAutoStart(AppSettings settings, Func<bool> createTask)
    {
        try
        {
            // Save first: if creating the task fails, the app tries again at its next start.
            settings.Update(s => s with { StartWithWindowsInTray = true, AutoStartChoiceRecorded = true });
            return createTask() ? 0 : 3;
        }
        catch (Exception ex)
        {
            WriteCrashLog("RegisterAutoStart.Exception", ex);
            return 3;
        }
    }

    internal static void WriteCrashLog(string source, Exception? ex) =>
        AppendCrashLog(CrashLogPath, source, ex, MaxCrashLogBytes);

    internal static void AppendCrashLog(string path, string source, Exception? ex, long maxBytes)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            // Keep one previous log, so the file cannot grow without limit.
            var info = new FileInfo(path);
            if (info.Exists && info.Length >= maxBytes)
                File.Move(path, path + ".old", overwrite: true);

            var version = typeof(Entry).Assembly.GetName().Version?.ToString(3) ?? "?";
            var entry = $"[{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)}] [{source}] [Fosheptic {version} · {Environment.OSVersion.VersionString}]\n{ex}\n\n";
            File.AppendAllText(path, entry);
        }
        catch
        {
            // Never throw from crash logger.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint dwProcessId);
}
