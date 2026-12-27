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
    string OutputSummary);

internal sealed record FullHealthRepairResult(
    bool Success,
    IReadOnlyList<HealthRepairStepResult> Steps,
    string SummaryMessage);

internal sealed class WindowsUpdateAndHealthRepairService
{
    internal async Task<FullHealthRepairResult> RunFullHealthRepairAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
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
        var allSucceeded = true;

        foreach (var (stepName, exePath, args) in pipeline)
        {
            ct.ThrowIfCancellationRequested();
            var cmdDisplay = $"{Path.GetFileName(exePath)} {string.Join(' ', args)}";
            progress?.Report($"=== {stepName}: {cmdDisplay} ===");

            var stepResult = await RunPinnedStepAsync(stepName, exePath, args, progress, ct).ConfigureAwait(false);
            steps.Add(stepResult);

            if (!stepResult.Success)
                allSucceeded = false;
        }

        var passedCount = steps.Count(s => s.Success);
        var summary = allSucceeded
            ? UiText.Pick($"{steps.Count} onarım adımının hepsi başarıyla bitti.", $"All {steps.Count} Windows health repair steps completed successfully.")
            : UiText.Pick($"{steps.Count} onarım adımından {passedCount} tanesi hatasız bitti; ayrıntılar adımların çıktısında.", $"Completed {passedCount}/{steps.Count} repair steps without errors; review step output for details.");

        return new FullHealthRepairResult(allSucceeded, steps, summary);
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

        var tail = new Queue<string>(8);
        var stdoutTask = PumpStreamAsync(process.StandardOutput, tail, progress, ct);
        var stderrTask = PumpStreamAsync(process.StandardError, tail, progress, ct);

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);

        string summary;
        lock (tail)
        {
            summary = tail.Count > 0 ? string.Join(" | ", tail) : UiText.Pick($"Çıkış kodu {process.ExitCode}", $"Exit code {process.ExitCode}");
        }

        return new HealthRepairStepResult(stepName, cmdDisplay, process.ExitCode == 0, process.ExitCode, summary);
    }

    private static async Task PumpStreamAsync(
        StreamReader reader,
        Queue<string> tail,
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
            lock (tail)
            {
                if (tail.Count >= 6)
                    tail.Dequeue();
                tail.Enqueue(cleaned);
            }
        }
    }
}
