using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.UI;
using System.Text;

namespace Fosheptic.Scanner.SystemTools;

internal enum RepairCommandKind
{
    SfcScanNow,
    DismRestoreHealth,
    DismAnalyzeComponentStore,
    RebuildIconAndFontCache
}

internal sealed record RepairStreamLine(
    string Text,
    bool IsError,
    int? Percent);

internal sealed record RepairExecutionResult(
    RepairCommandKind Kind,
    bool Success,
    int ExitCode,
    string Summary,
    IReadOnlyList<string> OutputLines);

internal sealed record RestorePointInfo(
    uint SequenceNumber,
    string Description,
    string CreationTimeRaw,
    DateTimeOffset? CreationTime,
    uint RestorePointType,
    uint EventType);

internal sealed record RestorePointOperationResult(
    bool Success,
    string Message,
    uint? SequenceNumber = null);

internal sealed partial class DeepSystemCleanerAndRepair
{
    private readonly string? _localAppDataOverride;
    private readonly string? _windowsDirOverride;

    private const string FontCacheService = "FontCache";

    private readonly Func<IShellRestart> _shell;
    private readonly IServiceControl _services;
    private readonly Func<string, bool> _deleteOnRestart;

    internal DeepSystemCleanerAndRepair(
        string? localAppDataOverride = null,
        string? windowsDirOverride = null,
        Func<IShellRestart>? shell = null,
        IServiceControl? services = null,
        Func<string, bool>? deleteOnRestart = null)
    {
        _shell = shell ?? (() => new ExplorerShell());
        _services = services ?? new WindowsServiceControl();
        _deleteOnRestart = deleteOnRestart ?? (file => FileRemover.DeleteAtRestart([file]) == 1);
        _localAppDataOverride = localAppDataOverride;
        _windowsDirOverride = windowsDirOverride;
    }

    internal Task<RepairExecutionResult> RunRepairAsync(
        RepairCommandKind kind,
        IProgress<RepairStreamLine>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (kind == RepairCommandKind.RebuildIconAndFontCache)
            return Task.Run(() => RebuildIconAndFontCache(progress, cancellationToken), cancellationToken);

        var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrWhiteSpace(sys32))
            sys32 = @"C:\Windows\System32";

        var (fileName, arguments) = kind switch
        {
            RepairCommandKind.SfcScanNow => (Path.Combine(sys32, "sfc.exe"), "/scannow"),
            RepairCommandKind.DismRestoreHealth => (Path.Combine(sys32, "dism.exe"), "/Online /Cleanup-Image /RestoreHealth"),
            RepairCommandKind.DismAnalyzeComponentStore => (Path.Combine(sys32, "dism.exe"), "/Online /Cleanup-Image /AnalyzeComponentStore"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        return RunStreamingProcessAsync(kind, fileName, arguments, progress, cancellationToken);
    }

    /// <summary>
    /// The icon databases are open while Explorer runs and the font cache while its service runs, so both are
    /// stopped first and started again. The UI asks before this is called.
    /// </summary>
    private RepairExecutionResult RebuildIconAndFontCache(
        IProgress<RepairStreamLine>? progress,
        CancellationToken cancellationToken)
    {
        var output = new List<string>();
        var localApp = _localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winDir = _windowsDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var deleted = 0;
        var stayed = new List<string>();
        var problems = new List<string>();

        void Report(string msg, bool isErr = false, int? pct = null)
        {
            output.Add(msg);
            progress?.Report(new RepairStreamLine(msg, isErr, pct));
        }

        void Delete(IEnumerable<string> files)
        {
            foreach (var file in files)
            {
                if (!File.Exists(file)) continue;
                if (TryDeleteFile(file)) deleted++;
                else stayed.Add(file);
            }
        }

        static IEnumerable<string> Matching(string folder, string pattern)
        {
            try { return Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!string.IsNullOrWhiteSpace(localApp))
        {
            Report(UiText.Pick("Windows Gezgini kapatılıyor...", "Closing Windows Explorer..."), pct: 10);
            using var shell = _shell();
            var closed = shell.Stop();
            if (!closed)
                Report(UiText.Pick("Windows Gezgini kapatılamadı; kullanımdaki dosyalar kalabilir.", "Explorer could not be closed; files in use may stay."), isErr: true);
            try
            {
                var explorerDir = Path.Combine(localApp, "Microsoft", "Windows", "Explorer");
                Delete([Path.Combine(localApp, "IconCache.db")]);
                Delete(Matching(explorerDir, "iconcache_*.db"));
                Delete(Matching(explorerDir, "thumbcache_*.db"));
            }
            finally
            {
                if (!shell.Start())
                {
                    var message = UiText.Pick("Windows Gezgini geri açılmadı. Ctrl+Shift+Esc ile Görev Yöneticisi'ni açıp yeni görev olarak explorer.exe çalıştırın.", "Explorer did not come back. Open Task Manager with Ctrl+Shift+Esc and run explorer.exe as a new task.");
                    problems.Add(message);
                    Report(message, isErr: true);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(winDir) && !cancellationToken.IsCancellationRequested)
        {
            Report(UiText.Pick("Yazı tipi önbelleği hizmeti durduruluyor...", "Stopping the font cache service..."), pct: 60);
            var wasRunning = _services.IsRunning(FontCacheService) == true;
            if (wasRunning && _services.Stop(FontCacheService) is { Ok: false } stop)
                Report(UiText.Pick($"Yazı tipi önbelleği hizmeti durdurulamadı: {stop.Error}", $"The font cache service did not stop: {stop.Error}"), isErr: true);
            try
            {
                Delete(Matching(Path.Combine(winDir, "ServiceProfiles", "LocalService", "AppData", "Local", "FontCache"), "*.dat"));
                Delete([Path.Combine(winDir, "System32", "FNTCACHE.DAT")]);
            }
            finally
            {
                if (wasRunning && _services.Start(FontCacheService) is { Ok: false } start)
                {
                    var message = UiText.Pick($"Yazı tipi önbelleği hizmeti yeniden başlatılamadı: {start.Error}", $"The font cache service did not start again: {start.Error}");
                    problems.Add(message);
                    Report(message, isErr: true);
                }
            }
        }

        var scheduled = stayed.Count(file => _deleteOnRestart(file));
        var summary = UiText.Pick($"Simge ve yazı tipi önbelleği: {deleted} dosya silindi.", $"Icon and font cache: {deleted} files deleted.");
        if (scheduled > 0)
            summary += " " + UiText.Pick($"{scheduled} dosya kullanımda olduğu için kaldı; bilgisayarı yeniden başlatınca silinecek.", $"{scheduled} files were in use and stayed; they are deleted when you restart the PC.");
        if (stayed.Count > scheduled)
            summary += " " + UiText.Pick($"{stayed.Count - scheduled} dosya silinemedi ve duruyor.", $"{stayed.Count - scheduled} files could not be deleted and are still there.");
        foreach (var problem in problems)
            summary += " " + problem;
        if (cancellationToken.IsCancellationRequested)
            summary = UiText.Pick("İptal edildi. ", "Cancelled. ") + summary;
        Report(summary, pct: 100);

        var ok = stayed.Count == scheduled && problems.Count == 0 && !cancellationToken.IsCancellationRequested;
        return new RepairExecutionResult(RepairCommandKind.RebuildIconAndFontCache, ok, ok ? 0 : 1, summary, output);
    }

    internal static ProcessStartInfo BuildRepairStartInfo(RepairCommandKind kind, string fileName, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem,
            CreateNoWindow = true
        };
        // sfc.exe writes UTF-16 when its output is redirected.
        if (kind == RepairCommandKind.SfcScanNow)
        {
            psi.StandardOutputEncoding = Encoding.Unicode;
            psi.StandardErrorEncoding = Encoding.Unicode;
        }
        return psi;
    }

    /// <summary>ERROR_SUCCESS_REBOOT_REQUIRED: the work is done and Windows finishes it at the next start.</summary>
    internal const int RestartNeededExitCode = 3010;

    internal static string CommandName(RepairCommandKind kind) => kind switch
    {
        RepairCommandKind.SfcScanNow => "SFC /scannow",
        RepairCommandKind.DismRestoreHealth => "DISM /RestoreHealth",
        RepairCommandKind.DismAnalyzeComponentStore => "DISM /AnalyzeComponentStore",
        _ => UiText.Pick("Simge ve yazı tipi önbelleği", "Icon and font cache")
    };

    /// <summary>
    /// Exit code 0 from SFC does not mean the files are fine, so its own closing message is shown:
    /// the lines after the last progress line, whatever the Windows language is.
    /// </summary>
    internal static (bool Success, string Summary) SummarizeRepair(
        RepairCommandKind kind,
        int exitCode,
        IReadOnlyList<string> output)
    {
        if (kind != RepairCommandKind.SfcScanNow)
        {
            var name = CommandName(kind);
            return exitCode switch
            {
                0 => (true, UiText.Pick($"{name} tamamlandı.", $"{name} completed.")),
                RestartNeededExitCode => (true, UiText.Pick($"{name} tamamlandı; bitmesi için bilgisayarı yeniden başlatın.", $"{name} completed; restart the PC to finish.")),
                _ => (false, UiText.Pick($"{name} {exitCode} koduyla çıktı.", $"{name} exited with code {exitCode}."))
            };
        }

        var lastProgress = -1;
        for (var i = 0; i < output.Count; i++)
        {
            if (TryParsePercent(output[i]) is not null)
                lastProgress = i;
        }
        var closing = lastProgress >= 0
            ? output.Skip(lastProgress + 1).ToList()
            : output.TakeLast(3).ToList();
        var message = string.Join(" ", closing);

        // Only the known English and Turkish wordings; other languages still show the message itself.
        var unrepaired = message.Contains("unable to", StringComparison.OrdinalIgnoreCase) ||
                         message.Contains("could not", StringComparison.OrdinalIgnoreCase) ||
                         message.Contains("onaramadı", StringComparison.OrdinalIgnoreCase) ||
                         message.Contains("gerçekleştiremedi", StringComparison.OrdinalIgnoreCase);
        var shown = message.Length > 0
            ? message
            : UiText.Pick("(mesaj yok)", "(no message)");
        return (exitCode == 0 && !unrepaired, UiText.Pick(
            $"SFC bitti (çıkış kodu {exitCode}). Windows'un mesajı: {shown}",
            $"SFC finished (exit code {exitCode}). Windows says: {shown}"));
    }

    internal static async Task<RepairExecutionResult> RunStreamingProcessAsync(
        RepairCommandKind kind,
        string fileName,
        string arguments,
        IProgress<RepairStreamLine>? progress,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return new RepairExecutionResult(kind, false, -1, "Supported on Windows only.", ["Supported on Windows only."]);

        var output = new List<string>();
        var psi = BuildRepairStartInfo(kind, fileName, arguments);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
                return new RepairExecutionResult(kind, false, -1, UiText.Pick($"{Path.GetFileName(fileName)} başlatılamadı.", $"Failed to start {Path.GetFileName(fileName)}."), output);
        }
        catch (Exception ex)
        {
            var msg = UiText.Pick($"{Path.GetFileName(fileName)} açılamadı: {ex.Message}", $"Unable to launch {Path.GetFileName(fileName)}: {ex.Message}");
            output.Add(msg);
            return new RepairExecutionResult(kind, false, -1, msg, output);
        }

        using var reg = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill race.
            }
        });

        var stdoutTask = ReadStreamAsync(process.StandardOutput, isError: false, output, progress, cancellationToken);
        var stderrTask = ReadStreamAsync(process.StandardError, isError: true, output, progress, cancellationToken);

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The registration above has killed the process tree.
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new RepairExecutionResult(kind, false, -1, UiText.Pick($"{CommandName(kind)} iptal edildi.", $"{CommandName(kind)} cancelled."), output);
        }

        var (ok, summary) = SummarizeRepair(kind, process.ExitCode, output);
        return new RepairExecutionResult(kind, ok, process.ExitCode, summary, output);
    }

    private static async Task ReadStreamAsync(
        StreamReader reader,
        bool isError,
        List<string> sink,
        IProgress<RepairStreamLine>? progress,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;

            var cleaned = line.Replace("\0", string.Empty).Trim();
            if (cleaned.Length == 0) continue;

            int? pct = TryParsePercent(cleaned);
            lock (sink)
            {
                sink.Add(cleaned);
            }
            progress?.Report(new RepairStreamLine(cleaned, isError, pct));
        }
    }

    internal static int? TryParsePercent(string line)
    {
        var match = PercentRegex().Match(line);
        if (!match.Success) return null;
        if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
        {
            return Math.Clamp((int)Math.Round(val), 0, 100);
        }
        return null;
    }

    internal static IReadOnlyList<RestorePointInfo> ListRestorePoints()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var list = new List<RestorePointInfo>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\default");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT SequenceNumber, Description, CreationTime, RestorePointType, EventType FROM SystemRestore"));
            foreach (ManagementObject obj in searcher.Get())
            {
                var seq = Convert.ToUInt32(obj["SequenceNumber"] ?? 0u, CultureInfo.InvariantCulture);
                var desc = obj["Description"]?.ToString() ?? string.Empty;
                var rawTime = obj["CreationTime"]?.ToString() ?? string.Empty;
                var rpType = Convert.ToUInt32(obj["RestorePointType"] ?? 0u, CultureInfo.InvariantCulture);
                var evType = Convert.ToUInt32(obj["EventType"] ?? 0u, CultureInfo.InvariantCulture);

                DateTimeOffset? parsed = null;
                if (rawTime.Length >= 14)
                {
                    try
                    {
                        parsed = new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(rawTime));
                    }
                    catch
                    {
                        // Ignore malformed WMI timestamp.
                    }
                }

                list.Add(new RestorePointInfo(seq, desc, rawTime, parsed, rpType, evType));
            }
        }
        catch
        {
            return [];
        }

        return list.OrderByDescending(r => r.SequenceNumber).ToList();
    }

    internal static RestorePointOperationResult CreateRestorePoint(
        string description,
        uint restorePointType = 12, // MODIFY_SETTINGS
        uint eventType = 100)       // BEGIN_SYSTEM_CHANGE
    {
        if (!OperatingSystem.IsWindows())
            return new RestorePointOperationResult(false, "Windows System Restore is supported on Windows only.");

        return CreateRestorePoint(description, ListRestorePoints, text => InvokeCreateRestorePoint(text, restorePointType, eventType));
    }

    /// <summary>
    /// Windows returns success even when it skips the point (one per 24 hours by default), so the newest
    /// sequence number is compared before and after.
    /// </summary>
    internal static RestorePointOperationResult CreateRestorePoint(
        string description,
        Func<IReadOnlyList<RestorePointInfo>> list,
        Func<string, uint> create)
    {
        if (string.IsNullOrWhiteSpace(description))
            return new RestorePointOperationResult(false, UiText.Pick("Geri yükleme noktası için bir açıklama girin.", "Restore point description is required."));

        try
        {
            var before = list().Select(r => r.SequenceNumber).DefaultIfEmpty().Max();
            var returnVal = create(description.Trim());
            if (returnVal != 0)
                return new RestorePointOperationResult(false, UiText.Pick($"Geri yükleme noktası oluşturulamadı (WMI kodu {returnVal}).", $"CreateRestorePoint failed with WMI return code {returnVal}."));

            var after = list().Select(r => r.SequenceNumber).DefaultIfEmpty().Max();
            if (after > before)
                return new RestorePointOperationResult(true, UiText.Pick("Geri yükleme noktası oluşturuldu.", "Restore point created."), after);

            return after == 0
                ? new RestorePointOperationResult(false, UiText.Pick(
                    "Windows başarılı dedi ama nokta listede görünmüyor. Sistem Korumasının açık olduğunu kontrol edin.",
                    "Windows reported success but no restore point is listed. Check that System Protection is on."))
                : new RestorePointOperationResult(false, UiText.Pick(
                    "Yeni geri yükleme noktası oluşturulmadı. Windows, son 24 saatte bir nokta yapıldıysa yenisini atlar.",
                    "No new restore point was made. Windows skips it when one was already made in the last 24 hours."));
        }
        catch (UnauthorizedAccessException)
        {
            return new RestorePointOperationResult(false, UiText.Pick("Geri yükleme noktası için yönetici izni gerekir.", "Administrator privileges are required to create a Windows Restore Point."));
        }
        catch (ManagementException mex)
        {
            return new RestorePointOperationResult(false, UiText.Pick($"Sistem Geri Yükleme hatası: {mex.Message}", $"System Restore WMI error: {mex.Message}"));
        }
        catch (Exception ex)
        {
            return new RestorePointOperationResult(false, UiText.Pick($"Geri yükleme noktası oluşturulamadı: {ex.Message}", $"Failed to create restore point: {ex.Message}"));
        }
    }

    private static uint InvokeCreateRestorePoint(string description, uint restorePointType, uint eventType)
    {
        var scope = new ManagementScope(@"\\.\root\default");
        scope.Connect();

        using var systemRestoreClass = new ManagementClass(scope, new ManagementPath("SystemRestore"), null);
        using var inParams = systemRestoreClass.GetMethodParameters("CreateRestorePoint");
        inParams["Description"] = description;
        inParams["RestorePointType"] = restorePointType;
        inParams["EventType"] = eventType;

        using var outParams = systemRestoreClass.InvokeMethod("CreateRestorePoint", inParams, null);
        return Convert.ToUInt32(outParams?["ReturnValue"] ?? 1u, CultureInfo.InvariantCulture);
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return false;
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"(\d{1,3}(?:\.\d+)?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentRegex();
}
