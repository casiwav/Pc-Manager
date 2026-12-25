using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class SteamRegionsTests : IDisposable
{
    private readonly string _lang = UiText.Lang;

    public void Dispose() => UiText.Lang = _lang;

    [Fact]
    public void Reads_one_address_per_region_and_skips_the_unusable_ones()
    {
        var regions = SteamRegions.Parse("""
            { "pops": {
              "fra": { "desc": "Frankfurt (Germany)", "relays": [ { "ipv4": "155.133.226.68" }, { "ipv4": "155.133.226.70" } ] },
              "ctu": { "desc": "No relays" },
              "bad": { "desc": "Not an address", "relays": [ { "ipv4": "example.com" } ] },
              "six": { "desc": "IPv6", "relays": [ { "ipv4": "::1" } ] },
              "odd": [],
              "dvie": { "desc": "Datapacket Vienna (Austria)", "relays": [ { "ipv4": "152.233.52.81" } ] },
              "waw": { "relays": [ { "ipv4": "155.133.230.100" } ] }
            } }
            """);
        Assert.Equal([new("CS2 · Frankfurt (Germany)", "155.133.226.68"), new("CS2 · Vienna (Austria)", "152.233.52.81"), new("CS2 · waw", "155.133.230.100")], regions);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{ "pops": 3 }""")]
    public void A_broken_list_gives_no_regions(string json) => Assert.Empty(SteamRegions.Parse(json));

    [Fact]
    public void Nearest_regions_come_first_and_silent_ones_are_left_out()
    {
        GamePingTarget a = new("CS2 · A", "1.0.0.1"), b = new("CS2 · B", "1.0.0.2"), c = new("CS2 · C", "1.0.0.3");
        Assert.Equal([c, a], SteamRegions.Nearest([a, b, c], [70, null, 40], 5));
        Assert.Equal([c], SteamRegions.Nearest([a, b, c], [70, null, 40], 1));
        Assert.Equal([c, a], SteamRegions.Nearest([a, b, c, a with { Host = "1.0.0.4" }], [70, null, 40, 90], 5));
    }

    [Fact]
    public void Says_which_region_is_closest_or_why_there_is_none()
    {
        UiText.Lang = "tr";
        GamePingResult near = new("CS2 · Frankfurt (Germany)", "1.0.0.1", 48.2, 48, 49, 0.3, 0), dns = new("Google", "8.8.8.8", 20, 20, 20, 0, 0),
            silent = new("Google", "8.8.8.8", null, null, null, null, 100);
        Assert.Equal("Size en yakın bölge: Frankfurt (Germany), 48 ms.", ScanWindow.DescribeGamePing([near, dns]));
        Assert.StartsWith("Oyun sunucularının listesi alınamadı", ScanWindow.DescribeGamePing([dns]));
        Assert.StartsWith("Hiçbir sunucu", ScanWindow.DescribeGamePing([silent]));
    }
}
