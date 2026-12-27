using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>Start type and state of Windows services, changed through the service manager.</summary>
internal interface IServiceControl
{
    /// <summary>0 boot, 1 system, 2 automatic, 3 manual, 4 disabled; null when the service is not there.</summary>
    int? StartType(string name);

    /// <summary>Null when the service is not there or its state cannot be read.</summary>
    bool? IsRunning(string name);

    /// <param name="delayed">"Automatic (Delayed Start)" for an automatic service; null keeps what the service has now.</param>
    (bool Ok, string Error) SetStart(string name, int start, bool? delayed = null);
    (bool Ok, string Error) Stop(string name);
    (bool Ok, string Error) Start(string name);
}

/// <summary>sc.exe for changes, so that the service manager knows at once; every change is read back.</summary>
internal sealed partial class WindowsServiceControl : IServiceControl
{
    private const int AlreadyRunning = 1056;
    private const int NotRunning = 1062;

    private readonly Func<IReadOnlyList<string>, (int Code, string Output)> _run;
    private readonly Func<string, int?> _readStart;
    private readonly Func<string, bool> _readDelayed;
    private readonly TimeSpan _wait;

    internal WindowsServiceControl(
        Func<IReadOnlyList<string>, (int Code, string Output)>? run = null,
        Func<string, int?>? readStart = null,
        TimeSpan? wait = null,
        Func<string, bool>? readDelayed = null)
    {
        _run = run ?? RunSc;
        _readStart = readStart ?? (name => ReadValue(name, "Start"));
        _readDelayed = readDelayed ?? (name => ReadValue(name, "DelayedAutostart") == 1);
        _wait = wait ?? TimeSpan.FromSeconds(15);
    }

    public int? StartType(string name) => IsName(name) ? _readStart(name) : null;

    public bool? IsRunning(string name) => State(name) switch
    {
        null => null,
        1 => false,
        _ => true // starting, stopping and paused services are still loaded
    };

    public (bool Ok, string Error) SetStart(string name, int start, bool? delayed = null)
    {
        var word = start switch { 0 => "boot", 1 => "system", 2 => "auto", 3 => "demand", 4 => "disabled", _ => null };
        if (word is null || !IsName(name)) return (false, UiText.Pick("Geçersiz hizmet ayarı.", "Invalid service setting."));

        // Plain "auto" also switches the delay off, so a delayed service has to be asked for by name.
        var late = start == 2 && (delayed ?? _readDelayed(name));
        if (late) word = "delayed-auto";

        var (code, output) = _run(["config", name, "start=", word]);
        if (code != 0) return (false, Failure(code, output));
        return _readStart(name) == start && (start != 2 || _readDelayed(name) == late)
            ? (true, string.Empty)
            : (false, UiText.Pick("Windows başlangıç türünü değiştirmedi.", "Windows did not change the start type."));
    }

    public (bool Ok, string Error) Stop(string name) => Change(name, "stop", NotRunning, wantRunning: false);

    public (bool Ok, string Error) Start(string name) => Change(name, "start", AlreadyRunning, wantRunning: true);

    private (bool Ok, string Error) Change(string name, string verb, int harmless, bool wantRunning)
    {
        if (!IsName(name)) return (false, UiText.Pick("Geçersiz hizmet adı.", "Invalid service name."));

        var (code, output) = _run([verb, name]);
        if (code != 0 && code != harmless) return (false, Failure(code, output));

        // sc returns while the service is still on its way.
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (State(name) == (wantRunning ? 4 : 1)) return (true, string.Empty);
            if (clock.Elapsed >= _wait) break;
            Thread.Sleep(250);
        }

        return (false, wantRunning
            ? UiText.Pick("Hizmet başlamadı.", "The service did not start.")
            : UiText.Pick("Hizmet durmadı.", "The service did not stop."));
    }

    private int? State(string name)
    {
        if (!IsName(name)) return null;
        var (code, output) = _run(["query", name]);
        if (code != 0) return null;
        var match = StateLine().Match(output);
        return match.Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    private static bool IsName(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.Any(c => char.IsControl(c) || c is '\\' or '/' or '"');

    private static string Failure(int code, string output)
    {
        var text = output.Trim();
        return text.Length > 0 ? text : UiText.Pick($"sc.exe {code} koduyla bitti.", $"sc.exe ended with code {code}.");
    }

    private static int? ReadValue(string name, string value)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return key?.GetValue(value) as int?;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static (int Code, string Output) RunSc(IReadOnlyList<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ToolOutput.Oem,
                StandardErrorEncoding = ToolOutput.Oem
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process is null) return (-1, UiText.Pick("sc.exe başlatılamadı.", "Failed to start sc.exe."));

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                return (-1, UiText.Pick("sc.exe zaman aşımına uğradı.", "sc.exe timed out."));
            }

            return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return (-1, ex.Message);
        }
    }

    [GeneratedRegex(@"STATE\s*:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex StateLine();
}
