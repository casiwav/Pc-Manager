using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>
/// Finds the Counter-Strike 2 regions closest to this PC. The addresses come from the public list the game itself uses,
/// because a fixed address is only near for some people: the one used before was in Seoul.
/// </summary>
internal static class SteamRegions
{
    internal const string ListAddress = "https://api.steampowered.com/ISteamApps/GetSDRConfig/v1/?appid=730";
    private const int MaxListBytes = 2 * 1024 * 1024;
    private const int MaxRegions = 120;

    /// <summary>The closest regions, nearest first. Empty when the list cannot be read or nothing answers.</summary>
    internal static async Task<IReadOnlyList<GamePingTarget>> FindNearestAsync(int count, CancellationToken token)
    {
        var regions = await DownloadAsync(token).ConfigureAwait(false);
        var times = new long?[regions.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, regions.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = token },
            async (i, ct) =>
            {
                try
                {
                    using var ping = new Ping();
                    var reply = await ping.SendPingAsync(regions[i].Host, 700).WaitAsync(ct).ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success) times[i] = reply.RoundtripTime;
                }
                catch (PingException) { }
            }).ConfigureAwait(false);
        return Nearest(regions, times, count);
    }

    internal static IReadOnlyList<GamePingTarget> Nearest(IReadOnlyList<GamePingTarget> regions, IReadOnlyList<long?> times, int count) =>
        regions.Zip(times).Where(p => p.Second.HasValue).OrderBy(p => p.Second).Select(p => p.First).DistinctBy(r => r.TargetName).Take(count).ToList();

    private static async Task<IReadOnlyList<GamePingTarget>> DownloadAsync(CancellationToken token)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = MaxListBytes };
            return Parse(await client.GetStringAsync(ListAddress, token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return [];
        }
    }

    /// <summary>One address for each region that has its own servers.</summary>
    internal static IReadOnlyList<GamePingTarget> Parse(string json)
    {
        var found = new List<GamePingTarget>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("pops", out var pops) || pops.ValueKind != JsonValueKind.Object) return found;
            foreach (var pop in pops.EnumerateObject())
            {
                if (found.Count == MaxRegions) break;
                if (pop.Value.ValueKind != JsonValueKind.Object ||
                    !pop.Value.TryGetProperty("relays", out var relays) || relays.ValueKind != JsonValueKind.Array || relays.GetArrayLength() == 0 ||
                    relays[0].ValueKind != JsonValueKind.Object || !relays[0].TryGetProperty("ipv4", out var ip) || ip.ValueKind != JsonValueKind.String ||
                    !IPAddress.TryParse(ip.GetString(), out var address) || address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                var name = pop.Value.TryGetProperty("desc", out var desc) && desc.ValueKind == JsonValueKind.String ? desc.GetString() : null;
                name = string.IsNullOrWhiteSpace(name) ? pop.Name : name.Trim();
                // Some cities are listed once more for a rented data centre. The player only cares about the city.
                if (name.StartsWith("Datapacket ", StringComparison.Ordinal)) name = name["Datapacket ".Length..];
                found.Add(new($"CS2 · {(name.Length > 60 ? name[..60] : name)}", address.ToString()));
            }
        }
        catch (JsonException)
        {
            found.Clear();
        }
        return found;
    }
}
