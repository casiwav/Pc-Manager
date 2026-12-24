using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Xunit;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class BusyButtonTests
{
    [Fact]
    public void A_button_can_be_held_once_and_is_restored_afterwards() => WpfHost.Run(() =>
    {
        var button = new Button { IsEnabled = true };
        var first = BusyButton.Hold(button);
        Assert.NotNull(first);
        Assert.False(button.IsHitTestVisible);
        Assert.Null(BusyButton.Hold(button));

        // A job may switch its own button off; the guard must not undo that.
        button.IsEnabled = false;
        first.Dispose();
        first.Dispose();
        Assert.True(button.IsHitTestVisible);
        Assert.False(button.IsEnabled);
        Assert.Equal(1, button.Opacity);

        using var again = BusyButton.Hold(button);
        Assert.NotNull(again);
    });

    [Fact]
    public void A_sender_that_is_not_a_control_is_never_blocked()
    {
        using var a = BusyButton.Hold(null);
        using var b = BusyButton.Hold(new object());
        Assert.NotNull(a);
        Assert.NotNull(b);
    }

    [Theory]
    [InlineData("Discord.exe", true)]
    [InlineData("obs64", true)]
    [InlineData("chrome.exe", false)]
    public void Game_mode_leaves_chat_and_recording_apps_at_full_speed(string executable, bool companion) =>
        Assert.Equal(companion, GameModeAndPowerService.IsGameCompanion(executable));
}
