using System.Diagnostics;
using System.IO;
using System.Text;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record HealthRepairStepResult(
    string StepName,
    string Command,
    bool Success,
    int ExitCode,
    string OutputSummary,
    bool RestartNeeded = false);

internal sealed record FullHealthRepairResult(
    bool Success,
    IReadOnlyList<HealthRepairStepResult> Steps,
    string SummaryMessage);

internal sealed class WindowsUpdateAndHealthRepairService
{
    internal async Task<FullHealthRepairResult> RunFullHealthRepairAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        Func<string, string, string[], IProgress<string>?, CancellationToken, Task<HealthRepairStepResult>>? stepRunner = null)
    {
        var runStep = stepRunner ?? RunPinnedStepAsync;
        if (!OperatingSystem.IsWindows())
        {
            const string msg = "Windows Health Repair is supported on Windows only.";
            return new FullHealthRepairResult(false, [], msg);
        }

        var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrWhiteSpace(sys32))
            sys32 = @"C:\Windows\System32";

        var sysDriveRoot = Path.GetPathRoot(sys32) ?? @"C:\";
        var driveArg = sysDriveRoot.TrimEnd('\\');
        if (driveArg.Length == 0)
            driveArg = "C:";

        var dismExe = Path.Combine(sys32, "DISM.exe");
        var sfcExe = Path.Combine(sys32, "sfc.exe");
        var chkdskExe = Path.Combine(sys32, "chkdsk.exe");

        var pipeline = new (string StepName, string ExePath, string[] Args)[]
        {
            ("1/4 DISM Component Cleanup", dismExe, ["/Online", "/Cleanup-Image", "/StartComponentCleanup"]),
            ("2/4 DISM RestoreHealth", dismExe, ["/Online", "/Cleanup-Image", "/RestoreHealth"]),
            ("3/4 System File Checker (SFC)", sfcExe, ["/scannow"]),
            ("4/4 Check Disk Online Scan", chkdskExe, [driveArg, "/scan"])
        };

        var steps = new List<HealthRepairStepResult>(pipeline.Length);
        var cancelled = false;

        foreach (var (stepName, exePath, args) in pipeline)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var cmdDisplay = $"{Path.GetFileName(exePath)} {string.Join(' ', args)}";
            progress?.Report($"=== {stepName}: {cmdDisplay} ===");

            try
            {
                steps.Add(await runStep(stepName, exePath, args, progress, ct).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
        }

        cancelled |= ct.IsCancellationRequested;
        return SummarizePipeline(steps, pipeline.Select(p => p.StepName).ToList(), cancelled);
    }

    internal static FullHealthRepairResult SummarizePipeline(
        IReadOnlyList<HealthRepairStepResult> steps,
        IReadOnlyList<string> allStepNames,
        bool cancelled)
    {
        var passed = steps.Count(s => s.Success);
        var failed = steps.Where(s => !s.Success).ToList();
        var allSucceeded = !cancelled && failed.Count == 0 && steps.Count == allStepNames.Count;

        var text = new StringBuilder();
        text.Append(allSucceeded
            ? UiText.Pick($"{steps.Count} onarım adımının hepsi bitti.", $"All {steps.Count} repair steps finished.")
            : cancelled
                ? UiText.Pick($"Onarım iptal edildi: {allStepNames.Count} adımdan {passed} tanesi bitti.", $"Repair cancelled: {passed} of {allStepNames.Count} steps finished.")
                : UiText.Pick($"{allStepNames.Count} onarım adımından {passed} tanesi bitti.", $"{passed} of {allStepNames.Count} repair steps finished."));

        foreach (var step in failed)
            text.Append(' ').Append(UiText.Pick($"Tamamlanamadı: {step.StepName} ({step.OutputSummary})", $"Not completed: {step.StepName} ({step.OutputSummary})"));

        var notRun = allStepNames.Skip(steps.Count).ToList();
        if (notRun.Count > 0)
            text.Append(' ').Append(UiText.Pick($"Çalıştırılmadı: {string.Join(", ", notRun)}.", $"Not run: {string.Join(", ", notRun)}."));
        if (steps.Any(s => s.RestartNeeded))
            text.Append(' ').Append(UiText.Pick("Onarımın bitmesi için bilgisayarı yeniden başlatın.", "Restart the PC to finish the repair."));

        return new FullHealthRepairResult(allSucceeded, steps, text.ToString());
    }

    /// <summary>One step's verdict. SFC exits with 0 even when it could not repair files, so its own message decides.</summary>
    internal static HealthRepairStepResult JudgeStep(
        string stepName,
        string command,
        bool isSfc,
        int exitCode,
        IReadOnlyList<string> output)
    {
        if (isSfc)
        {
            var (ok, summary) = DeepSystemCleanerAndRepair.SummarizeRepair(RepairCommandKind.SfcScanNow, exitCode, output);
            return new(stepName, command, ok, exitCode, summary);
        }

        var restart = exitCode == DeepSystemCleanerAndRepair.RestartNeededExitCode;
        var tail = output.Count > 0 ? string.Join(" | ", output.TakeLast(6)) : UiText.Pick($"Çıkış kodu {exitCode}", $"Exit code {exitCode}");
        return new(stepName, command, exitCode == 0 || restart, exitCode, tail, restart);
    }

    private static async Task<HealthRepairStepResult> RunPinnedStepAsync(
        string stepName,
        string exePath,
        string[] args,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var cmdDisplay = $"{Path.GetFileName(exePath)} {string.Join(' ', args)}";
        if (!File.Exists(exePath))
        {
            var missing = UiText.Pick($"Program bulunamadı: {exePath}", $"Binary not found: {exePath}");
            progress?.Report(missing);
            return new HealthRepairStepResult(stepName, cmdDisplay, false, -1, missing);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem,
            CreateNoWindow = true
        };
        // sfc.exe writes UTF-16 when its output is redirected.
        if (Path.GetFileName(exePath).Equals("sfc.exe", StringComparison.OrdinalIgnoreCase)) psi.Reads(Encoding.Unicode);
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
                return new HealthRepairStepResult(stepName, cmdDisplay, false, -1, UiText.Pick($"{Path.GetFileName(exePath)} başlatılamadı.", $"Failed to start {Path.GetFileName(exePath)}."));
        }
        catch (Exception ex)
        {
            var err = UiText.Pick($"{Path.GetFileName(exePath)} açılamadı: {ex.Message}", $"Unable to launch {Path.GetFileName(exePath)}: {ex.Message}");
            progress?.Report(err);
            return new HealthRepairStepResult(stepName, cmdDisplay, false, -1, err);
        }

        using var reg = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore race when process already exited.
            }
        });

        var output = new List<string>();
        var stdoutTask = PumpStreamAsync(process.StandardOutput, output, progress, ct);
        var stderrTask = PumpStreamAsync(process.StandardError, output, progress, ct);

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);

        var isSfc = Path.GetFileName(exePath).Equals("sfc.exe", StringComparison.OrdinalIgnoreCase);
        lock (output)
            return JudgeStep(stepName, cmdDisplay, isSfc, process.ExitCode, output);
    }

    private static async Task PumpStreamAsync(
        StreamReader reader,
        List<string> sink,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;

            var cleaned = line.Replace("\0", string.Empty).Trim();
            if (cleaned.Length == 0) continue;

            progress?.Report(cleaned);
            lock (sink)
                sink.Add(cleaned);
        }
    }
}
