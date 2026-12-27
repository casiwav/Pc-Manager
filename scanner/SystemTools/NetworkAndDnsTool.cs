using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

public sealed record DnsProviderPreset(
    string Id,
    string Name,
    string PrimaryIpv4,
    string SecondaryIpv4,
    string Description,
    string PrimaryIpv6 = "",
    string SecondaryIpv6 = "");

public sealed record DnsBenchmarkResult(
    DnsProviderPreset Provider,
    double? AverageLatencyMs,
    double? MinLatencyMs,
    double? MaxLatencyMs,
    double? JitterMs,
    double PacketLossPercent,
    int SamplesSent,
    int SamplesSucceeded,
    bool IsReachable);

public sealed record NetworkAdapterDnsInfo(
    string InterfaceName,
    string Description,
    string InterfaceType,
    bool IsDhcpDns,
    IReadOnlyList<string> CurrentDnsServers,
    IReadOnlyList<string>? ConfiguredIpv6 = null);

public sealed record DnsAdapterBackupEntry(
    string InterfaceName,
    bool WasDhcp,
    IReadOnlyList<string> PreviousDnsServers,
    IReadOnlyList<string>? PreviousIpv6Servers = null);

public sealed record DnsBackupState(
    DateTimeOffset SavedAt,
    IReadOnlyList<DnsAdapterBackupEntry> Adapters);

public sealed record NetworkOperationResult(bool Success, string Message, bool RebootRecommended = false);

public sealed record NetworkRepairStepResult(string StepName, bool Success, string Output);

public sealed record NetworkRepairResult(
    bool AllSucceeded,
    bool RebootRecommended,
    IReadOnlyList<NetworkRepairStepResult> Steps,
    string Summary);

public sealed class NetworkAndDnsTool
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public static IReadOnlyList<DnsProviderPreset> BuiltInProviders { get; } =
    [
        new("cloudflare", "Cloudflare", "1.1.1.1", "1.0.0.1", "Fast privacy-focused public DNS.", "2606:4700:4700::1111", "2606:4700:4700::1001"),
        new("google", "Google Public DNS", "8.8.8.8", "8.8.4.4", "Global anycast public DNS by Google.", "2001:4860:4860::8888", "2001:4860:4860::8844"),
        new("quad9", "Quad9", "9.9.9.9", "149.112.112.112", "Security-focused DNS with malicious domain blocking.", "2620:fe::fe", "2620:fe::9"),
        new("adguard", "AdGuard DNS", "94.140.14.14", "94.140.15.15", "Blocks ads, trackers, and phishing domains.", "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff"),
        new("opendns", "OpenDNS", "208.67.222.222", "208.67.220.220", "Cisco OpenDNS with reliable anycast routing.", "2620:119:35::35", "2620:119:53::53")
    ];

    public string BackupPath { get; }

    private readonly Func<string, string?> _readNameServer;
    private readonly Func<string, string, int, (bool Success, string StdOut, string StdErr)> _runTool;
    private readonly Func<IReadOnlyList<NetworkAdapterDnsInfo>> _adapters;
    private readonly Func<string, string?>? _readNameServer6;

    public NetworkAndDnsTool(string? backupPath = null)
        : this(backupPath, null, null, null)
    {
    }

    internal NetworkAndDnsTool(
        string? backupPath,
        Func<string, string?>? readNameServer,
        Func<string, string, int, (bool Success, string StdOut, string StdErr)>? runTool,
        Func<IReadOnlyList<NetworkAdapterDnsInfo>>? adapters,
        Func<string, string?>? readNameServer6 = null)
    {
        // With a substitute IPv4 reader and no IPv6 one, IPv6 is unknown and left alone.
        _readNameServer6 = readNameServer6 ?? (readNameServer is null ? ReadRegistryNameServer6 : null);
        _readNameServer = readNameServer ?? ReadRegistryNameServer;
        _runTool = runTool ?? RunSystemTool;
        _adapters = adapters ?? EnumerateActiveAdapters;
        BackupPath = string.IsNullOrWhiteSpace(backupPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "backups", "dns-backup.json")
            : backupPath;
    }

    public static DnsBenchmarkResult ComputeLatencyStats(DnsProviderPreset provider, IReadOnlyList<double?> rttSamplesMs)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(rttSamplesMs);

        var total = rttSamplesMs.Count;
        if (total == 0)
        {
            return new DnsBenchmarkResult(provider, null, null, null, null, 100.0, 0, 0, false);
        }

        var valid = rttSamplesMs.Where(x => x.HasValue && x.Value >= 0).Select(x => x!.Value).ToList();
        var succeeded = valid.Count;
        var lossPct = Math.Round((double)(total - succeeded) / total * 100.0, 1);

        if (succeeded == 0)
        {
            return new DnsBenchmarkResult(provider, null, null, null, null, lossPct, total, 0, false);
        }

        var avg = Math.Round(valid.Average(), 2);
        var min = Math.Round(valid.Min(), 2);
        var max = Math.Round(valid.Max(), 2);

        double jitter = 0;
        if (valid.Count > 1)
        {
            double diffSum = 0;
            for (var i = 1; i < valid.Count; i++)
                diffSum += Math.Abs(valid[i] - valid[i - 1]);
            jitter = Math.Round(diffSum / (valid.Count - 1), 2);
        }

        return new DnsBenchmarkResult(
            Provider: provider,
            AverageLatencyMs: avg,
            MinLatencyMs: min,
            MaxLatencyMs: max,
            JitterMs: jitter,
            PacketLossPercent: lossPct,
            SamplesSent: total,
            SamplesSucceeded: succeeded,
            IsReachable: true);
    }

    public static byte[] BuildDnsQueryPacket(string domain, ushort transactionId = 0x1A2B)
    {
        if (string.IsNullOrWhiteSpace(domain))
            throw new ArgumentException("Domain cannot be empty.", nameof(domain));

        var labels = domain.Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        using var ms = new MemoryStream(64);
        // Header: ID (2), Flags (2: 0x0100 RD=1), QDCOUNT=1, ANCOUNT=0, NSCOUNT=0, ARCOUNT=0
        ms.WriteByte((byte)(transactionId >> 8));
        ms.WriteByte((byte)(transactionId & 0xFF));
        ms.WriteByte(0x01);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x01);
        ms.Write([0, 0, 0, 0, 0, 0]);

        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length > 63)
                throw new ArgumentException("DNS label exceeds 63 bytes.", nameof(domain));
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }

        ms.WriteByte(0x00); // Root label
        ms.WriteByte(0x00);
        ms.WriteByte(0x01); // QTYPE = A
        ms.WriteByte(0x00);
        ms.WriteByte(0x01); // QCLASS = IN
        return ms.ToArray();
    }

    /// <summary>
    /// Runs an explicit user-triggered DNS latency benchmark across built-in providers.
    /// Zero background traffic is ever sent unless this method is invoked.
    /// </summary>
    public async Task<IReadOnlyList<DnsBenchmarkResult>> RunDnsBenchmarkAsync(
        int samplesPerProvider = 4,
        int timeoutMs = 1500,
        string probeDomain = "one.one.one.one",
        CancellationToken cancellationToken = default)
    {
        var samples = Math.Clamp(samplesPerProvider, 1, 10);
        var timeout = Math.Clamp(timeoutMs, 300, 5000);
        var results = new List<DnsBenchmarkResult>(BuiltInProviders.Count);

        foreach (var provider in BuiltInProviders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rtts = new List<double?>(samples);

            for (var i = 0; i < samples; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rtt = await ProbeDnsUdpAsync(provider.PrimaryIpv4, probeDomain, timeout, cancellationToken)
                    .ConfigureAwait(false);
                rtts.Add(rtt);
            }

            results.Add(ComputeLatencyStats(provider, rtts));
        }

        return results
            .OrderBy(r => r.IsReachable ? 0 : 1)
            .ThenBy(r => r.PacketLossPercent)
            .ThenBy(r => r.AverageLatencyMs ?? double.MaxValue)
            .ToList();
    }

    public IReadOnlyList<NetworkAdapterDnsInfo> GetActiveAdapters() => _adapters();

    /// <summary>
    /// The IPv4 servers typed in by the user (registry NameServer value). An empty list means DNS is automatic,
    /// whether or not the adapter gets its IP address from DHCP.
    /// </summary>
    internal static IReadOnlyList<string> ParseNameServer(string? nameServer) =>
        (nameServer ?? string.Empty)
            .Split([',', ' ', ';', '\0'], StringSplitOptions.RemoveEmptyEntries)
            .Where(IsValidIpv4)
            .ToList();

    internal NetworkAdapterDnsInfo BuildAdapterInfo(
        string interfaceId,
        string name,
        string description,
        string interfaceType,
        IReadOnlyList<string> effectiveServers)
    {
        var configured = ParseNameServer(_readNameServer(interfaceId));
        return new NetworkAdapterDnsInfo(
            InterfaceName: name,
            Description: description,
            InterfaceType: interfaceType,
            IsDhcpDns: configured.Count == 0,
            CurrentDnsServers: configured.Count == 0 ? effectiveServers : configured,
            ConfiguredIpv6: _readNameServer6 is null
                ? null
                : (_readNameServer6(interfaceId) ?? string.Empty)
                    .Split([',', ' ', ';', '\0'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(IsValidIpv6)
                    .ToList());
    }

    private static string? ReadRegistryNameServer6(string interfaceId)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{interfaceId}");
            return key?.GetValue("NameServer") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsValidIpv6(string? address) =>
        !string.IsNullOrWhiteSpace(address) &&
        IPAddress.TryParse(address.Trim(), out var ip) &&
        ip.AddressFamily == AddressFamily.InterNetworkV6;

    private static string? ReadRegistryNameServer(string interfaceId)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{interfaceId}");
            return key?.GetValue("NameServer") as string;
        }
        catch
        {
            return null;
        }
    }

    private IReadOnlyList<NetworkAdapterDnsInfo> EnumerateActiveAdapters()
    {
        var list = new List<NetworkAdapterDnsInfo>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var props = ni.GetIPProperties();
                // .NET also lists the filter layers of every adapter ("Ethernet-QoS Packet Scheduler-0000"). They have
                // no address of their own and DNS cannot be set on them.
                if (props.UnicastAddresses.Count == 0)
                    continue;

                var ipv4Dns = props.DnsAddresses
                    .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                    .Select(ip => ip.ToString())
                    .ToList();

                list.Add(BuildAdapterInfo(
                    ni.Id,
                    ni.Name,
                    ni.Description,
                    ni.NetworkInterfaceType.ToString(),
                    ipv4Dns));
            }
        }
        catch
        {
            // Return whatever was enumerated.
        }
        return list;
    }

    public DnsBackupState CaptureAndSaveDnsBackup(bool overwrite = false)
    {
        if (!overwrite && File.Exists(BackupPath))
        {
            var existing = ReadDnsBackup();
            if (existing is not null)
            {
                // Keep the original entries; only add adapters seen for the first time.
                var added = GetActiveAdapters()
                    .Where(a => !existing.Adapters.Any(e => e.InterfaceName.Equals(a.InterfaceName, StringComparison.OrdinalIgnoreCase)))
                    .Select(a => new DnsAdapterBackupEntry(a.InterfaceName, a.IsDhcpDns, a.CurrentDnsServers, a.ConfiguredIpv6))
                    .ToList();
                // Older backups have no IPv6 part; nothing had changed IPv6 then, so what is there now is the original.
                var adapters = GetActiveAdapters();
                var completed = existing.Adapters.Select(e => e.PreviousIpv6Servers is null &&
                        adapters.FirstOrDefault(a => a.InterfaceName.Equals(e.InterfaceName, StringComparison.OrdinalIgnoreCase))?.ConfiguredIpv6 is { } v6
                    ? e with { PreviousIpv6Servers = v6 }
                    : e).ToList();
                if (added.Count == 0 && completed.SequenceEqual(existing.Adapters))
                    return existing;

                var merged = existing with { Adapters = [.. completed, .. added] };
                SaveDnsBackup(merged);
                return merged;
            }
        }

        var entries = GetActiveAdapters()
            .Select(a => new DnsAdapterBackupEntry(a.InterfaceName, a.IsDhcpDns, a.CurrentDnsServers, a.ConfiguredIpv6))
            .ToList();

        var state = new DnsBackupState(DateTimeOffset.UtcNow, entries);
        SaveDnsBackup(state);
        return state;
    }

    public DnsBackupState? ReadDnsBackup()
    {
        try
        {
            if (!File.Exists(BackupPath))
                return null;
            var json = File.ReadAllText(BackupPath);
            return JsonSerializer.Deserialize<DnsBackupState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Restored adapters leave the backup, so the next change captures the servers in use at that time.</summary>
    private void ForgetRestoredAdapters(DnsBackupState backup, IReadOnlyList<DnsAdapterBackupEntry> restored)
    {
        var left = backup.Adapters
            .Where(a => !restored.Any(r => r.InterfaceName.Equals(a.InterfaceName, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        try
        {
            if (left.Count > 0) SaveDnsBackup(backup with { Adapters = left });
            else File.Move(BackupPath, BackupPath + ".restored", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The servers are already restored; a leftover backup only offers the same undo again.
        }
    }

    public void SaveDnsBackup(DnsBackupState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var dir = Path.GetDirectoryName(BackupPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(BackupPath, JsonSerializer.Serialize(state, JsonOptions));
    }

    public static bool IsValidIpv4(string? address) =>
        !string.IsNullOrWhiteSpace(address) &&
        IPAddress.TryParse(address.Trim(), out var ip) &&
        ip.AddressFamily == AddressFamily.InterNetwork;

    public NetworkOperationResult ApplyDnsPreset(string interfaceName, DnsProviderPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var result = ApplyCustomDns(interfaceName, preset.PrimaryIpv4, preset.SecondaryIpv4);
        if (!result.Success || preset.PrimaryIpv6.Length == 0)
            return result;

        // A network with IPv6 would otherwise keep asking the old server.
        var error = SetIpv6Dns(interfaceName, [preset.PrimaryIpv6, preset.SecondaryIpv6]);
        return error is null
            ? result
            : result with
            {
                Message = result.Message + " " + UiText.Pick(
                    $"IPv6 DNS ayarlanamadı; IPv6 üzerinden eski sunucu kullanılmaya devam edebilir. {error}",
                    $"The IPv6 DNS could not be set; the old server may still be used over IPv6. {error}")
            };
    }

    /// <summary>An empty list means automatic. Null when it worked, else what netsh said.</summary>
    private string? SetIpv6Dns(string interfaceName, IReadOnlyList<string> servers)
    {
        var safeName = interfaceName.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        var commands = servers.Count == 0
            ? [$"interface ipv6 set dnsservers name=\"{safeName}\" source=dhcp"]
            : servers.Where(IsValidIpv6).Select((server, i) => i == 0
                ? $"interface ipv6 set dnsservers name=\"{safeName}\" source=static address={server} validate=no"
                : $"interface ipv6 add dnsservers name=\"{safeName}\" address={server} index={i + 1} validate=no").ToList();
        foreach (var command in commands)
        {
            var (ok, output, err) = _runTool("netsh.exe", command, 4000);
            if (!ok) return (string.IsNullOrWhiteSpace(err) ? output : err).Trim();
        }
        return null;
    }

    public NetworkOperationResult ApplyCustomDns(string interfaceName, string primaryIpv4, string? secondaryIpv4 = null)
    {
        if (string.IsNullOrWhiteSpace(interfaceName))
            return new NetworkOperationResult(false, UiText.Pick("Ağ bağdaştırıcısı seçilmedi.", "Network interface name is required."));
        if (!IsValidIpv4(primaryIpv4))
            return new NetworkOperationResult(false, UiText.Pick("Birincil DNS geçerli bir IPv4 adresi olmalı.", "Primary DNS must be a valid IPv4 address."));
        if (!string.IsNullOrWhiteSpace(secondaryIpv4) && !IsValidIpv4(secondaryIpv4))
            return new NetworkOperationResult(false, UiText.Pick("İkincil DNS geçerli bir IPv4 adresi olmalı.", "Secondary DNS must be a valid IPv4 address."));

        CaptureAndSaveDnsBackup(overwrite: false);

        var safeName = interfaceName.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        var (ok1, out1, err1) = _runTool(
            "netsh.exe",
            $"interface ipv4 set dnsservers name=\"{safeName}\" source=static address={primaryIpv4.Trim()} validate=no",
            4000);

        if (!ok1)
        {
            if (string.IsNullOrWhiteSpace(err1)) err1 = out1;
            return new NetworkOperationResult(
                false,
                string.IsNullOrWhiteSpace(err1)
                    ? UiText.Pick("Birincil DNS değiştirilemedi (yönetici izni gerekebilir).", "Failed to set primary DNS (administrator privileges may be required).")
                    : err1.Trim());
        }

        if (!string.IsNullOrWhiteSpace(secondaryIpv4))
        {
            var (ok2, out2, err2) = _runTool(
                "netsh.exe",
                $"interface ipv4 add dnsservers name=\"{safeName}\" address={secondaryIpv4.Trim()} index=2 validate=no",
                4000);
            if (!ok2)
            {
                var detail = (string.IsNullOrWhiteSpace(err2) ? out2 : err2).Trim();
                return new NetworkOperationResult(false, UiText.Pick(
                    $"\"{safeName}\": birincil DNS ayarlandı ({primaryIpv4.Trim()}), ikincil DNS ({secondaryIpv4.Trim()}) ayarlanamadı. {detail}",
                    $"\"{safeName}\": the primary DNS was set ({primaryIpv4.Trim()}), but the secondary DNS ({secondaryIpv4.Trim()}) failed. {detail}").TrimEnd());
            }
        }

        return new NetworkOperationResult(true, UiText.Pick($"\"{safeName}\" için DNS değiştirildi ({primaryIpv4.Trim()}).", $"DNS updated on \"{safeName}\" ({primaryIpv4.Trim()})."));
    }

    public NetworkOperationResult RestoreDhcpDns(string interfaceName)
    {
        if (string.IsNullOrWhiteSpace(interfaceName))
            return new NetworkOperationResult(false, UiText.Pick("Ağ bağdaştırıcısı seçilmedi.", "Network interface name is required."));

        var safeName = interfaceName.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        var (ok, output, err) = _runTool(
            "netsh.exe",
            $"interface ipv4 set dnsservers name=\"{safeName}\" source=dhcp",
            4000);
        if (string.IsNullOrWhiteSpace(err)) err = output;

        return ok
            ? new NetworkOperationResult(true, UiText.Pick($"\"{safeName}\" yeniden otomatik (DHCP) DNS kullanıyor.", $"Restored automatic (DHCP) DNS on \"{safeName}\"."))
            : new NetworkOperationResult(false, string.IsNullOrWhiteSpace(err) ? UiText.Pick("Otomatik (DHCP) DNS'e dönülemedi.", "Failed to restore DHCP DNS.") : err.Trim());
    }

    /// <summary>
    /// Puts back the DNS settings saved before the first change. Without a saved entry nothing is touched: the
    /// servers there now may be ones the user typed in.
    /// </summary>
    public NetworkOperationResult RestoreDnsFromBackup(string? interfaceName = null)
    {
        var backup = ReadDnsBackup();
        IReadOnlyList<DnsAdapterBackupEntry> entries = backup?.Adapters ?? [];
        if (!string.IsNullOrWhiteSpace(interfaceName))
        {
            entries = entries.Where(e => e.InterfaceName.Equals(interfaceName, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
            if (entries.Count == 0)
            {
                return new NetworkOperationResult(false, UiText.Pick(
                    $"\"{interfaceName}\" için kayıtlı eski DNS yok; hiçbir şey değiştirilmedi.",
                    $"There is no saved DNS for \"{interfaceName}\"; nothing was changed."));
            }
        }

        if (entries.Count == 0)
            return new NetworkOperationResult(false, UiText.Pick("DNS yedeği bulunamadı.", "No DNS backup found."));

        var restored = new List<string>();
        var errors = new List<string>();

        foreach (var entry in entries)
        {
            var automatic = entry.WasDhcp || entry.PreviousDnsServers.Count == 0;
            var res = automatic
                ? RestoreDhcpDns(entry.InterfaceName)
                : ApplyCustomDns(
                    entry.InterfaceName,
                    entry.PreviousDnsServers[0],
                    entry.PreviousDnsServers.Count > 1 ? entry.PreviousDnsServers[1] : null);

            if (res.Success && entry.PreviousIpv6Servers is { } previous6 && SetIpv6Dns(entry.InterfaceName, previous6) is { } error6)
                res = new NetworkOperationResult(false, "IPv6: " + error6);

            if (res.Success)
            {
                var value = automatic
                    ? UiText.Pick("otomatik (DHCP)", "automatic (DHCP)")
                    : string.Join(", ", entry.PreviousDnsServers.Take(2));
                restored.Add($"{entry.InterfaceName}: {value}");
            }
            else
            {
                errors.Add($"{entry.InterfaceName}: {res.Message}");
            }
        }

        if (errors.Count == 0) ForgetRestoredAdapters(backup!, entries);

        return errors.Count == 0
            ? new NetworkOperationResult(true, UiText.Pick(
                $"Önceki DNS ayarları geri yüklendi ({string.Join(" | ", restored)}).",
                $"Restored previous DNS settings ({string.Join(" | ", restored)})."))
            : new NetworkOperationResult(false, string.Join(" | ", errors));
    }

    public NetworkRepairResult RunNetworkRepair()
    {
        var steps = new List<NetworkRepairStepResult>();

        var (dnsOk, dnsOut, dnsErr) = _runTool("ipconfig.exe", "/flushdns", 4000);
        steps.Add(new NetworkRepairStepResult(
            UiText.Pick("DNS önbelleğini boşaltma", "Flush DNS Resolver Cache"),
            dnsOk,
            string.IsNullOrWhiteSpace(dnsOut) ? dnsErr.Trim() : dnsOut.Trim()));

        var (winsockOk, wsOut, wsErr) = _runTool("netsh.exe", "winsock reset", 5000);
        steps.Add(new NetworkRepairStepResult(
            UiText.Pick("Winsock sıfırlama", "Reset Winsock Catalog"),
            winsockOk,
            string.IsNullOrWhiteSpace(wsOut) ? wsErr.Trim() : wsOut.Trim()));

        var (arpOk, arpOut, arpErr) = _runTool("netsh.exe", "interface ip delete arpcache", 4000);
        steps.Add(new NetworkRepairStepResult(
            UiText.Pick("ARP önbelleğini boşaltma", "Flush ARP Cache"),
            arpOk,
            string.IsNullOrWhiteSpace(arpOut) ? arpErr.Trim() : arpOut.Trim()));

        var allOk = steps.All(s => s.Success);
        var failed = string.Join("; ", steps.Where(s => !s.Success).Select(s => $"{s.StepName}: {s.Output}"));
        var summary = allOk
            ? UiText.Pick("Ağ onarımı bitti (DNS önbelleği, Winsock, ARP). Winsock için bilgisayarı yeniden başlatın.", "Network repair completed (DNS cache, Winsock, ARP cache). A reboot is recommended for Winsock changes.")
            : UiText.Pick($"Ağ onarımının bazı adımları başarısız oldu: {failed}", $"Some network repair steps failed: {failed}");

        return new NetworkRepairResult(allOk, RebootRecommended: winsockOk, steps, summary);
    }

    private static async Task<double?> ProbeDnsUdpAsync(string dnsIp, string domain, int timeoutMs, CancellationToken ct)
    {
        if (!IPAddress.TryParse(dnsIp, out var ip))
            return null;

        try
        {
            using var udp = new UdpClient(ip.AddressFamily);
            udp.Connect(ip, 53);

            var txId = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            var query = BuildDnsQueryPacket(domain, txId);

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(query, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            var response = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (response.Buffer.Length >= 12 &&
                response.Buffer[0] == (byte)(txId >> 8) &&
                response.Buffer[1] == (byte)(txId & 0xFF))
            {
                return Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static (bool Success, string StdOut, string StdErr) RunSystemTool(string exeName, string args, int timeoutMs)
    {
        var exePath = Path.Combine(Environment.SystemDirectory, exeName);
        if (!File.Exists(exePath))
            return (false, string.Empty, $"{exeName} not found.");

        try
        {
            var psi = new ProcessStartInfo(exePath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ToolOutput.Oem,
                StandardErrorEncoding = ToolOutput.Oem,
                WorkingDirectory = Environment.SystemDirectory
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, string.Empty, UiText.Pick("Windows aracı başlatılamadı.", "Failed to start system utility."));

            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (false, string.Empty, "Timed out.");
            }
            return (proc.ExitCode == 0, stdout, stderr);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return (false, string.Empty, ex.Message);
        }
    }
}
