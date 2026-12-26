using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Reflection;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Xunit;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class HomeStatusTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private readonly string _language = UiText.Lang;

    public HomeStatusTests() => UiText.Lang = "en";
    public void Dispose() => UiText.Lang = _language;

    private static HomeFacts Fine() => new()
    {
        Now = Now, ScansRead = true, LastScan = Now.AddDays(-1), LastClean = Now.AddDays(-3), Uptime = TimeSpan.FromDays(1),
        Security = new(true, true, "2.0", true, true)
    };

    [Fact]
    public void A_healthy_PC_has_nothing_to_do()
    {
        var status = HomeStatus.From(Fine());
        Assert.Equal(HomeLevel.Good, status.Level);
        Assert.Empty(status.Tasks);
    }

    [Fact]
    public void Nothing_is_called_good_before_the_saved_scans_were_read()
    {
        var status = HomeStatus.From(new HomeFacts { Now = Now });
        Assert.Equal(HomeLevel.Unknown, status.Level);
        Assert.Empty(status.Tasks);
    }

    [Fact]
    public void Without_a_scan_the_PC_is_unknown_not_good() =>
        Assert.Equal(HomeLevel.Unknown, HomeStatus.From(Fine() with { LastScan = null }).Level);

    [Fact]
    public void The_most_urgent_thing_is_the_headline()
    {
        var status = HomeStatus.From(Fine() with { Suspicious = 2, ToCheck = 5, LastClean = null });
        Assert.Equal(HomeLevel.Act, status.Level);
        Assert.Equal("2 suspicious files", status.Headline);
        Assert.Equal(["suspicious", "checks", "clean"], status.Tasks.Select(t => t.Id));
        Assert.Equal("3 findings to look at", status.Tasks[1].Title);
    }

    [Fact]
    public void Another_antivirus_is_as_good_as_the_one_of_Windows()
    {
        var off = Fine() with { Security = new(true, true, "2.0", true, false) };
        Assert.Equal("antivirus", Assert.Single(HomeStatus.From(off).Tasks).Id);
        Assert.Empty(HomeStatus.From(off with { Security = off.Security! with { OtherAntivirus = "Other AV" } }).Tasks);
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    public void An_old_scan_is_worth_a_look(int days, bool old) =>
        Assert.Equal(old, HomeStatus.From(Fine() with { LastScan = Now.AddDays(-days) }).Tasks.Any(t => t.Id == "old-scan"));

    [Fact]
    public void Every_button_on_Home_leads_somewhere() => WpfHost.Run(() =>
    {
        var windows = System.IO.Path.GetPathRoot(Environment.SystemDirectory)!;
        var everything = HomeStatus.From(Fine() with
        {
            Suspicious = 1, ToCheck = 2, LastScan = Now.AddDays(-90), LastClean = null, Uptime = TimeSpan.FromDays(20), NewVersion = "v9.9.9",
            Security = new(true, true, "2.0", true, false), Disks = [new(windows, "", "NTFS", 500, 3, 99)]
        });
        Assert.Equal(8, everything.Tasks.Count);
        var actions = new[] { "scan", "clean", "ram", "update" };
        Assert.All(everything.Tasks, t => Assert.True(actions.Contains(t.Page) || ScanWindow.HubForTab(t.Page) is not null, t.Page));
        Assert.Equal(everything.Tasks.Count, everything.Tasks.Select(t => t.Title).Distinct().Count());
    });

    [Theory]
    [InlineData(1000, 3, 3, 3)]
    [InlineData(600, 3, 3, 1)]  // two would leave one alone in the second row
    [InlineData(600, 4, 4, 2)]
    [InlineData(200, 4, 4, 1)]
    [InlineData(5000, 2, 4, 2)]
    public void Tiles_use_as_many_columns_as_fit(double width, int count, int most, int columns) =>
        Assert.Equal(columns, Tiles.ColumnsFor(width, count, most, 240, 10));

    [Fact]
    public void The_metal_rests_when_nobody_is_there_and_wakes_at_once()
    {
        Assert.Equal(1, MercuryView.Drowse(1, 1000, .016));
        Assert.Equal(1, MercuryView.Drowse(1, MercuryView.RestAfter, .016));
        var awake = 1.0;
        for (var i = 0; i < 31; i++) awake = MercuryView.Drowse(awake, MercuryView.RestAfter + 1, .1);
        Assert.Equal(0, awake);
        for (var i = 0; i < 6; i++) awake = MercuryView.Drowse(awake, 0, .1);
        Assert.Equal(1, awake);
    }

    [Fact]
    public void No_sphere_ever_leaves_the_part_that_is_drawn()
    {
        foreach (var splash in new[] { 0.0, 1.0 })
            for (var t = 0.0; t < 7200; t += .37)
                for (var i = 0; i < 7; i++)
                {
                    var s = MercuryView.Sphere(i, t, splash, new(9, 9), 0);
                    Assert.True(Math.Abs(s.X) + s.W < MercuryView.Widest, $"sphere {i} at {t}");
                }
    }

    [Fact]
    public void The_metal_steps_back_on_a_slow_card_but_not_for_a_single_hitch()
    {
        Assert.Equal(MercuryView.Pace.Full, MercuryView.Judge(MercuryView.Pace.Full, [16, 17, 900, 16, 17]));
        Assert.Equal(MercuryView.Pace.Light, MercuryView.Judge(MercuryView.Pace.Full, [33, 34, 33]));
        Assert.Equal(MercuryView.Pace.Light, MercuryView.Judge(MercuryView.Pace.Light, [33, 34, 33]));
        Assert.Equal(MercuryView.Pace.Still, MercuryView.Judge(MercuryView.Pace.Light, [66, 70, 68]));
        Assert.Equal(MercuryView.Pace.Full, MercuryView.Judge(MercuryView.Pace.Full, []));
    }

    [Fact]
    public void The_pictures_of_the_metal_are_in_the_program() => WpfHost.Run(() =>
    {
        foreach (var name in new[] { "room.jpg", "nave.jpg", "mercury.png", "f.png", "disk.png", "shield.png", "fan.png", "arrows.png", "hourglass.png" })
            Assert.True(MercuryEffect.Picture(name).PixelWidth > 20, name);
    });

    [Fact]
    public void Each_tab_opens_exactly_one_page_and_every_page_has_a_tab() => WpfHost.Run(() =>
    {
        var window = new ScanWindow();
        var open = typeof(ScanWindow).GetMethod("SwitchTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var bars = new[] { "SubNavSecurity", "SubNavClean", "SubNavSpeed", "SubNavSystem", "SubNavExpert", "SubNavSettings" };
        var pages = ((Panel)((FrameworkElement)window.FindName("PanelOverview")!).Parent).Children.OfType<FrameworkElement>()
            .Where(p => p.Name.StartsWith("Panel", StringComparison.Ordinal)).ToList();
        var seen = new HashSet<string> { "PanelOverview", "PanelUpdatesHub" };
        foreach (var tab in bars.SelectMany(b => ((Panel)window.FindName(b)!).Children.OfType<RadioButton>()))
        {
            open.Invoke(window, [(string)tab.Tag]);
            var shown = Assert.Single(pages, p => p.Visibility == Visibility.Visible);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)tab.Parent).Visibility);
            seen.Add(shown.Name);
        }
        Assert.Empty(pages.Select(p => p.Name).Except(seen));
        window.Close();
    });
}
