using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record FirewallRuleEntry(
    string RuleName,
    string Direction,
    string Action,
    string Program,
    bool Enabled)
{
    public string DirectionText => Direction == "In" ? UiText.Pick("Gelen", "Incoming") : UiText.Pick("Giden", "Outgoing");
}

/// <summary>Raw values of an INetFwRule; numbers instead of netsh's translated labels.</summary>
internal sealed record FirewallComRule(
    string? Name,
    int Direction,
    int Action,
    string? ApplicationName,
    bool Enabled);

internal sealed record FirewallOperationResult(
    bool Success,
    string RuleName,
    string Message);

internal sealed record LanDeviceEntry(
    string IpAddress,
    string MacAddress,
    string Type,
    string? Hostname = null);

internal sealed record GamePingTarget(
    string TargetName,
    string Host);

internal sealed record GamePingResult(
    string TargetName,
    string Host,
    double? AvgMs,
    double? MinMs,
    double? MaxMs,
    double? JitterMs,
    double PacketLossPercent);

internal sealed partial class FirewallAndNetworkGuardService
{
    internal const string RulePrefix = "Fosheptic-Block-";

    private static readonly HashSet<string> CriticalSystemBinaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe",
        "lsass.exe",
        "csrss.exe",
        "explorer.exe",
        "system",
        "wininit.exe",
        "services.exe",
        "smss.exe",
        "winlogon.exe",
        "dwm.exe",
        "ntoskrnl.exe"
    };

    /// <summary>Shown next to the game regions, to tell a slow connection from a far server.</summary>
    internal static readonly IReadOnlyList<GamePingTarget> InternetTargets =
    [
        new("Cloudflare", "1.1.1.1"),
        new("Google", "8.8.8.8"),
        new("Quad9", "9.9.9.9")
    ];

    private const int NetFwRuleDirectionIn = 1;
    private const int NetFwActionAllow = 1;

    private readonly Func<IEnumerable<FirewallComRule>> _readRules;

    private readonly Func<bool?> _firewallOn;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<(bool Success, string StdOut, string StdErr)>> _run;

    internal FirewallAndNetworkGuardService(
        Func<IEnumerable<FirewallComRule>>? readRules = null,
        Func<bool?>? firewallOn = null,
        Func<ProcessStartInfo, CancellationToken, Task<(bool Success, string StdOut, string StdErr)>>? run = null)
    {
        _readRules = readRules ?? ReadWindowsFirewallRules;
        _firewallOn = firewallOn ?? ReadFirewallOn;
        _run = run ?? RunProcessAsync;
    }

    /// <summary>False when the firewall is off for any network the PC is on now; null when Windows does not say.</summary>
    private static bool? ReadFirewallOn()
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
        if (type is null) return null;
        object? policy = null;
        try
        {
            policy = Activator.CreateInstance(type);
            if (policy is null) return null;
            dynamic firewall = policy;
            int current = firewall.CurrentProfileTypes;
            foreach (var profile in new[] { 1, 2, 4 })
            {
                if ((current & profile) != 0 && !(bool)firewall.FirewallEnabled[profile]) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
        finally
        {
            if (policy is not null) Marshal.FinalReleaseComObject(policy);
        }
    }

    internal static bool IsCriticalWindowsBinary(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return true;

        var trimmed = exePath.Trim().Trim('"');
        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        return CriticalSystemBinaries.Contains(fileName) ||
               CriticalSystemBinaries.Contains(Path.GetFileNameWithoutExtension(fileName));
    }

    internal static string BuildRuleName(string exePath)
    {
        var baseName = Path.GetFileNameWithoutExtension(exePath.Trim().Trim('"'));
        var sanitized = Regex.Replace(baseName, @"[^A-Za-z0-9_.-]", "_");
        if (string.IsNullOrWhiteSpace(sanitized))
            sanitized = "app";
        return $"{RulePrefix}{sanitized}";
    }

    internal static ProcessStartInfo? BuildBlockFirewallStartInfo(string exePath, string ruleName)
    {
        if (string.IsNullOrWhiteSpace(exePath) || exePath.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(ruleName) || ruleName.Any(char.IsControl))
        {
            return null;
        }

        var netsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
        var fullExe = Path.GetFullPath(exePath.Trim().Trim('"'));

        var psi = new ProcessStartInfo
        {
            FileName = netsh,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem
        };
        psi.ArgumentList.Add("advfirewall");
        psi.ArgumentList.Add("firewall");
        psi.ArgumentList.Add("add");
        psi.ArgumentList.Add("rule");
        psi.ArgumentList.Add($"name={ruleName}");
        psi.ArgumentList.Add("dir=out");
        psi.ArgumentList.Add("action=block");
        psi.ArgumentList.Add($"program={fullExe}");
        psi.ArgumentList.Add("enable=yes");
        return psi;
    }

    internal static ProcessStartInfo? BuildUnblockFirewallStartInfo(string ruleName)
    {
        if (string.IsNullOrWhiteSpace(ruleName) || ruleName.Any(char.IsControl) ||
            !ruleName.StartsWith(RulePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var netsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
        var psi = new ProcessStartInfo
        {
            FileName = netsh,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem
        };
        psi.ArgumentList.Add("advfirewall");
        psi.ArgumentList.Add("firewall");
        psi.ArgumentList.Add("delete");
        psi.ArgumentList.Add("rule");
        psi.ArgumentList.Add($"name={ruleName}");
        return psi;
    }

    internal async Task<FirewallOperationResult> BlockExecutableInternetAsync(
        string exePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || exePath.Any(char.IsControl))
            return new FirewallOperationResult(false, string.Empty, UiText.Pick("Program yolu geçersiz.", "Invalid executable path."));

        if (IsCriticalWindowsBinary(exePath))
            return new FirewallOperationResult(false, string.Empty, UiText.Pick("Windows'un temel programları engellenemez.", "Refused to block critical Windows OS binary."));

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(exePath.Trim().Trim('"'));
        }
        catch (Exception ex)
        {
            return new FirewallOperationResult(false, string.Empty, UiText.Pick($"Geçersiz yol: {ex.Message}", $"Invalid path: {ex.Message}"));
        }

        if (!File.Exists(fullPath))
            return new FirewallOperationResult(false, string.Empty, UiText.Pick("Program diskte yok.", "Target executable does not exist on disk."));

        var rules = await ListFoshepticFirewallRulesAsync(cancellationToken).ConfigureAwait(false);
        var existing = rules.FirstOrDefault(r => r.Action == "Block" && r.Direction == "Out" && r.Enabled &&
            r.Program.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return new FirewallOperationResult(true, existing.RuleName, WithFirewallState(UiText.Pick(
                $"{Path.GetFileName(fullPath)} zaten engelli ({existing.RuleName}).",
                $"{Path.GetFileName(fullPath)} is already blocked ({existing.RuleName}).")));
        }

        // Two programs with the same file name need two names, or unblocking one would free both.
        var ruleName = BuildRuleName(fullPath);
        if (rules.Any(r => r.RuleName.Equals(ruleName, StringComparison.OrdinalIgnoreCase)))
            ruleName += "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant())))[..8];
        var psi = BuildBlockFirewallStartInfo(fullPath, ruleName);
        if (psi is null)
            return new FirewallOperationResult(false, ruleName, UiText.Pick("Güvenlik duvarı komutu oluşturulamadı.", "Failed to construct netsh command."));

        var (ok, stdout, stderr) = await _run(psi, cancellationToken).ConfigureAwait(false);
        return ok
            ? new FirewallOperationResult(true, ruleName, WithFirewallState(UiText.Pick($"{Path.GetFileName(fullPath)} artık internete çıkamaz ({ruleName}).", $"Blocked outbound internet for {Path.GetFileName(fullPath)} ({ruleName}).")))
            : new FirewallOperationResult(false, ruleName, string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
    }

    internal async Task<FirewallOperationResult> UnblockExecutableInternetAsync(
        string ruleName,
        CancellationToken cancellationToken = default)
    {
        var psi = BuildUnblockFirewallStartInfo(ruleName);
        if (psi is null)
            return new FirewallOperationResult(false, ruleName ?? string.Empty, UiText.Pick("Bu kural Fosheptic'e ait değil.", "Invalid or non-Fosheptic firewall rule name."));

        var (ok, stdout, stderr) = await _run(psi, cancellationToken).ConfigureAwait(false);
        return ok
            ? new FirewallOperationResult(true, ruleName, UiText.Pick($"Güvenlik duvarı kuralı silindi: {ruleName}.", $"Removed firewall rule {ruleName}."))
            : new FirewallOperationResult(false, ruleName, string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
    }

    private string WithFirewallState(string message) => _firewallOn() == false
        ? UiText.Pick(
            "Kural yazıldı ama Windows Güvenlik Duvarı kapalı: açılana kadar hiçbir şey engellenmez.",
            "The rule is saved, but Windows Firewall is off: nothing is blocked until it is turned on.")
        : message;

    // netsh translates its labels with the Windows display language, so rules are read through the
    // firewall's COM API (HNetCfg.FwPolicy2) instead. Reading does not require elevation.
    internal Task<IReadOnlyList<FirewallRuleEntry>> ListFoshepticFirewallRulesAsync(
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<FirewallRuleEntry>>(() =>
        {
            try
            {
                return SelectFoshepticRules(_readRules());
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException
                or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                return [];
            }
        }, cancellationToken);

    internal static IReadOnlyList<FirewallRuleEntry> SelectFoshepticRules(IEnumerable<FirewallComRule> rules) =>
        rules
            .Where(static r => r.Name?.StartsWith(RulePrefix, StringComparison.OrdinalIgnoreCase) == true)
            .Select(static r => new FirewallRuleEntry(
                r.Name!,
                r.Direction == NetFwRuleDirectionIn ? "In" : "Out",
                r.Action == NetFwActionAllow ? "Allow" : "Block",
                r.ApplicationName ?? string.Empty,
                r.Enabled))
            .ToList();

    private static List<FirewallComRule> ReadWindowsFirewallRules()
    {
        var result = new List<FirewallComRule>();
        var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
        if (policyType is null)
            return result;

        object? policy = null;
        object? rules = null;
        try
        {
            policy = Activator.CreateInstance(policyType);
            if (policy is null)
                return result;

            rules = (object)((dynamic)policy).Rules;
            foreach (var item in (IEnumerable)rules)
            {
                if (item is null)
                    continue;

                try
                {
                    dynamic rule = item;
                    string? name = rule.Name;
                    if (name?.StartsWith(RulePrefix, StringComparison.OrdinalIgnoreCase) != true)
                        continue;

                    result.Add(new FirewallComRule(
                        name,
                        (int)rule.Direction,
                        (int)rule.Action,
                        (string?)rule.ApplicationName,
                        (bool)rule.Enabled));
                }
                finally
                {
                    Marshal.FinalReleaseComObject(item);
                }
            }
        }
        finally
        {
            if (rules is not null) Marshal.FinalReleaseComObject(rules);
            if (policy is not null) Marshal.FinalReleaseComObject(policy);
        }

        return result;
    }

    internal async Task<IReadOnlyList<LanDeviceEntry>> ScanLanDevicesAsync(
        bool resolveHostnames = false,
        CancellationToken cancellationToken = default)
    {
        var arpExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "arp.exe");
        if (!File.Exists(arpExe))
            return [];

        var psi = new ProcessStartInfo
        {
            FileName = arpExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem
        };
        psi.ArgumentList.Add("-a");

        // The address table only knows devices this PC has talked to, so the local network is asked first.
        await PingLocalNetworkAsync(cancellationToken).ConfigureAwait(false);

        var (_, stdout, _) = await RunProcessAsync(psi, cancellationToken).ConfigureAwait(false);
        var entries = ParseArpOutput(stdout);

        if (!resolveHostnames || entries.Count == 0)
            return entries;

        var enriched = new LanDeviceEntry[entries.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, entries.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
            async (idx, ct) =>
            {
                var entry = entries[idx];
                var host = await HostNameWithinAsync(Dns.GetHostEntryAsync(entry.IpAddress), TimeSpan.FromMilliseconds(400), ct)
                    .ConfigureAwait(false);

                enriched[idx] = entry with { Hostname = host };
            }).ConfigureAwait(false);

        return enriched;
    }

    /// <summary>
    /// The name, or null after the limit. A lookup that fails later is still observed, so an address with no name
    /// does not end up in the crash log.
    /// </summary>
    internal static async Task<string?> HostNameWithinAsync(Task<IPHostEntry> lookup, TimeSpan limit, CancellationToken cancellationToken = default)
    {
        _ = lookup.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            return (await lookup.WaitAsync(limit, cancellationToken).ConfigureAwait(false)).HostName;
        }
        catch (Exception ex) when (ex is TimeoutException or System.Net.Sockets.SocketException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task PingLocalNetworkAsync(CancellationToken cancellationToken)
    {
        // Only home-sized networks (/24) around each adapter with a gateway.
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .SelectMany(a =>
            {
                var bytes = a.Address.GetAddressBytes();
                return Enumerable.Range(1, 254).Select(last => new IPAddress([bytes[0], bytes[1], bytes[2], (byte)last]));
            })
            .Distinct();

        await Parallel.ForEachAsync(
            addresses,
            new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = cancellationToken },
            async (address, _) =>
            {
                using var ping = new Ping();
                try { await ping.SendPingAsync(address, 300).ConfigureAwait(false); }
                catch (PingException) { }
            }).ConfigureAwait(false);
    }

    internal static IReadOnlyList<LanDeviceEntry> ParseArpOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var list = new List<LanDeviceEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var match = ArpLineRegex().Match(line);
            if (!match.Success)
                continue;

            var ip = match.Groups["ip"].Value;
            var mac = match.Groups["mac"].Value.Replace('-', ':').ToUpperInvariant();
            var type = match.Groups["type"].Value.ToLowerInvariant();

            // Broadcast and multicast (224 to 239) are groups, not devices.
            if (mac is "FF:FF:FF:FF:FF:FF" || IPAddress.TryParse(ip, out var address) && address.GetAddressBytes()[0] is >= 224 and <= 239)
                continue;

            if (seen.Add($"{ip}|{mac}"))
                list.Add(new LanDeviceEntry(ip, mac, type));
        }

        return list;
    }

    internal async Task<IReadOnlyList<GamePingResult>> RunGamePingBenchmarkAsync(
        IReadOnlyList<GamePingTarget>? targetsOverride = null,
        int pingsPerTarget = 4,
        int timeoutMs = 1500,
        CancellationToken cancellationToken = default)
    {
        var targets = targetsOverride ?? [.. await SteamRegions.FindNearestAsync(5, cancellationToken).ConfigureAwait(false), .. InternetTargets];
        var count = Math.Clamp(pingsPerTarget, 1, 10);
        var results = new GamePingResult[targets.Count];

        await Parallel.ForEachAsync(
            Enumerable.Range(0, targets.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = cancellationToken },
            async (idx, ct) =>
            {
                var target = targets[idx];
                var samples = new List<double?>(count);
                using var ping = new Ping();

                for (var i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var reply = await ping.SendPingAsync(target.Host, timeoutMs).WaitAsync(ct).ConfigureAwait(false);
                        samples.Add(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
                    }
                    catch
                    {
                        samples.Add(null);
                    }
                }

                results[idx] = ComputePingStats(target.TargetName, target.Host, samples);
            }).ConfigureAwait(false);

        return results;
    }

    internal static GamePingResult ComputePingStats(
        string targetName,
        string host,
        IReadOnlyList<double?> samplesMs)
    {
        if (samplesMs.Count == 0)
            return new GamePingResult(targetName, host, null, null, null, null, 100.0);

        var ok = samplesMs.Where(static s => s.HasValue).Select(static s => s!.Value).ToList();
        var loss = Math.Round(((samplesMs.Count - ok.Count) / (double)samplesMs.Count) * 100.0, 1);

        if (ok.Count == 0)
            return new GamePingResult(targetName, host, null, null, null, null, loss);

        var avg = Math.Round(ok.Average(), 2);
        var min = Math.Round(ok.Min(), 2);
        var max = Math.Round(ok.Max(), 2);

        double jitter = 0;
        if (ok.Count > 1)
        {
            var diffs = 0.0;
            for (var i = 1; i < ok.Count; i++)
                diffs += Math.Abs(ok[i] - ok[i - 1]);
            jitter = Math.Round(diffs / (ok.Count - 1), 2);
        }

        return new GamePingResult(targetName, host, avg, min, max, jitter, loss);
    }

    private static async Task<(bool Success, string StdOut, string StdErr)> RunProcessAsync(
        ProcessStartInfo psi,
        CancellationToken cancellationToken)
    {
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, string.Empty, UiText.Pick("İşlem başlatılamadı.", "Failed to start process."));

            var outTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            var errTask = proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return (proc.ExitCode == 0, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    [GeneratedRegex(@"^\s*(?<ip>\d{1,3}(?:\.\d{1,3}){3})\s+(?<mac>[0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})\s+(?<type>\w+)", RegexOptions.CultureInvariant)]
    private static partial Regex ArpLineRegex();
}
