using System.Drawing;
using Xunit;

namespace GuiPilot.Tests;

public sealed class BackgroundGuardTests
{
    [Theory]
    [InlineData(1, false, true, true, false)]
    [InlineData(0, false, false, false, false)]
    [InlineData(2, false, true, true, true)]
    [InlineData(3, true, false, false, true)]
    [InlineData(3, false, true, false, true)]
    [InlineData(3, false, true, true, false)]
    [InlineData(3, false, false, false, false)]
    public void OnlyTargetOrItsPopupTriggers(int foreground, bool owned, bool samePid, bool visible, bool expected)
    {
        Assert.Equal(expected, BackgroundGuard.IsActivation(new IntPtr(1), new IntPtr(foreground),
            new IntPtr(2), owned, samePid, visible));
    }

    [Theory]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, true, true, true)]
    public void RestoreRequiresUninterruptedOwnership(bool input, bool left, bool same, bool valid, bool expected)
    {
        Assert.Equal(expected, BackgroundGuard.RestoreAllowed(input, left, same, valid));
    }

    [Fact]
    public void APhysicalMoveIsNotCursorTheft()
    {
        var moved = new Point(20, 30);
        Assert.False(BackgroundGuard.CursorChanged(Point.Empty, moved, 1, 2));
        Assert.False(BackgroundGuard.CursorChanged(null, moved, 1, 1));
        Assert.False(BackgroundGuard.CursorChanged(moved, moved, 1, 1));
        Assert.True(BackgroundGuard.CursorChanged(Point.Empty, moved, 1, 1));
    }

    [Theory]
    [InlineData("Edit", true)]
    [InlineData("WindowsForms10.EDIT.app.0.378734a", true)]
    [InlineData("RichEditD2DPT", false)]
    [InlineData("CustomEdit", false)]
    public void SetTextRequiresKnownEditClass(string name, bool expected) =>
        Assert.Equal(expected, Actions.PlainEdit(name));

    [Fact]
    public void SendNotificationPrecedesFirstDispatchAndIsNotRepeated()
    {
        int sent = 0;
        var trace = new Actions.Trace { OnSent = () => sent++ };
        trace.Dispatch(CancellationToken.None, () => Assert.Equal(1, sent));
        trace.Dispatch(CancellationToken.None, () => Assert.Equal(1, sent));
        Assert.Equal(1, sent);
    }

    [Theory]
    [InlineData("a\nb", "a\r\nb", true)]
    [InlineData("", "", true)]
    [InlineData("abc", "ab", false)]
    [InlineData("", null, false)]
    public void ReadbackRequiresCompleteValue(string expected, string actual, bool matches) =>
        Assert.Equal(matches, Actions.MatchesWrite(expected, actual));

    [Fact]
    public void SubmitRejectsFocusOnAnotherChild()
    {
        var child = new IntPtr(2);
        var error = Assert.Throws<PilotException>(() =>
            Actions.ConfirmBackgroundRecipient(true, child, new IntPtr(3), new IntPtr(1), child));
        Assert.Equal("submit_target_mismatch", error.Code);
    }

    [Fact]
    public void CancellationDuringValidationPreventsLateDispatch()
    {
        using var stop = new CancellationTokenSource();
        var trace = new Actions.Trace { Validate = () => stop.Cancel() };
        Assert.Throws<OperationCanceledException>(() => trace.Dispatch(stop.Token, () => throw new InvalidOperationException()));
        Assert.False(trace.Sent);
        Assert.Equal(0, trace.InFlight);
    }

    [Fact]
    public void FailedProviderReleasesInFlightMarkerAndKeepsUnknownOutcome()
    {
        var trace = new Actions.Trace();
        int active = 0;
        var error = Assert.Throws<PilotException>(() => trace.Dispatch(CancellationToken.None, () =>
        {
            active = trace.InFlight;
            throw new InvalidOperationException();
        }));
        Assert.Equal(1, active);
        Assert.Equal(0, trace.InFlight);
        Assert.True(trace.Sent);
        Assert.Equal("outcome_unknown", error.Code);
    }
}
