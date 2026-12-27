using Fosheptic.Scanner.SystemTools;
using Xunit;

namespace Fosheptic.Tests;

public sealed class WindowsServiceControlTests
{
    [Fact]
    public void SetStart_UsesScConfig_AndReportsWhenTheValueDidNotChange()
    {
        var calls = new List<string>();
        var stored = 2;
        var control = new WindowsServiceControl(
            args => { calls.Add(string.Join(' ', args)); return (0, string.Empty); },
            _ => stored);

        Assert.False(control.SetStart("DiagTrack", 4).Ok);
        Assert.Equal("config DiagTrack start= disabled", calls[0]);

        stored = 4;
        Assert.True(control.SetStart("DiagTrack", 4).Ok);
    }

    [Theory]
    [InlineData(true, false, "delayed-auto")]
    [InlineData(false, true, "auto")]
    [InlineData(null, true, "delayed-auto")]
    [InlineData(null, false, "auto")]
    public void AutomaticStart_KeepsItsDelay(bool? asked, bool now, string word)
    {
        var delayed = now;
        var control = new WindowsServiceControl(
            args => { Assert.Equal(word, args[3]); delayed = args[3] == "delayed-auto"; return (0, string.Empty); },
            _ => 2,
            readDelayed: _ => delayed);

        Assert.True(control.SetStart("Spooler", 2, asked).Ok);
    }

    [Fact]
    public void Stop_IsOnlyDoneWhenTheStateSaysStopped()
    {
        var state = 4;
        var control = new WindowsServiceControl(
            args => args[0] == "query" ? (0, $"        STATE              : {state}  X") : (0, string.Empty),
            _ => 4,
            TimeSpan.Zero);

        Assert.True(control.IsRunning("DiagTrack"));
        Assert.False(control.Stop("DiagTrack").Ok);

        state = 1;
        Assert.False(control.IsRunning("DiagTrack"));
        Assert.True(control.Stop("DiagTrack").Ok);
    }

    [Fact]
    public void MissingService_HasNoState_AndRefusalIsReported()
    {
        var control = new WindowsServiceControl(_ => (1060, "not installed"), _ => null);

        Assert.Null(control.IsRunning("Nothing"));
        Assert.Null(control.StartType("Nothing"));
        var stop = control.Stop("Nothing");
        Assert.False(stop.Ok);
        Assert.Equal("not installed", stop.Error);
    }
}
