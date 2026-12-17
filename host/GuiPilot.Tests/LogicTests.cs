using System.Drawing;
using System.Text.Json.Nodes;
using Xunit;

namespace GuiPilot.Tests;

public sealed class LogicTests
{
    [Fact]
    public void CoordinatesUseWindowPhysicalOrigin()
    {
        var bounds = new Rectangle(-1440, 60, 900, 500);
        Assert.Equal(new Point(-1420, 90), Coordinates.Screen(20, 30, "window", bounds));
        Assert.Equal(new Point(-50, 170), Coordinates.Screen(-50, 170, "screen", bounds));
        Assert.Equal(new Rectangle(40, 20, 5, 5), Coordinates.Relative(new Rectangle(-1400, 80, 5, 5), bounds.Location));
        Assert.Equal(unchecked((int)0x0003FFFE), Coordinates.Pack(new Point(-2, 3)).ToInt32());
    }

    [Theory]
    [InlineData("ctrl+a", 17, 65)]
    [InlineData("ALT+F4", 18, 115)]
    [InlineData("shift+enter", 16, 13)]
    public void ParsesChords(string text, int modifier, int key) => Assert.Equal(new[] { modifier, key }, Keyboard.Parse(text));

    [Fact]
    public void RejectsInvalidChordsAndCoordinates()
    {
        Assert.Throws<PilotException>(() => Keyboard.Parse("a+ctrl"));
        Assert.Throws<PilotException>(() => Keyboard.Parse("f25"));
        Assert.Throws<PilotException>(() => Coordinates.Screen(0, 0, "logical", Rectangle.Empty));
    }

    [Fact]
    public void PolicyBlocksProtectedWindowsAndRequiresConsent()
    {
        var defaults = new Policy(null);
        var configured = new Policy(JsonNode.Parse("{\"policy\":{\"allowForegroundInput\":false,\"blockedProcesses\":[\"Custom*\"]}}"));
        Assert.True(defaults.Blocked("KeePassXC", "Vault"));
        Assert.True(defaults.Blocked("Browser", "请输入付款金额"));
        Assert.False(defaults.Blocked("Notepad", "Notes"));
        Assert.True(configured.Blocked("CustomApp", ""));
        Assert.True(defaults.AllowsInput(false, false));
        Assert.True(defaults.AllowsInput(false, true));
        Assert.False(configured.AllowsInput(false, true));
        Assert.True(configured.AllowsInput(true, false));
    }

    [Fact]
    public void MainDesktopCannotBindNonLoopbackOrAlternatePort()
    {
        Assert.Throws<ArgumentException>(() => Settings.Parse(new[] { "--bind", "0.0.0.0" }));
        Assert.Throws<ArgumentException>(() => Settings.Parse(new[] { "--port", "38421" }));
        var sandbox = Settings.Parse(new[] { "--mode", "sandbox", "--port", "38421", "--test-hooks" });
        Assert.True(sandbox.Sandbox);
        Assert.True(sandbox.TestHooks);
    }

    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("a b", "\"a b\"")]
    [InlineData("a\\", "\"a\\\\\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    public void QuotesWindowsProcessArguments(string text, string expected) => Assert.Equal(expected, Native.Quote(text));

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(2300, 2300)]
    [InlineData(60001, 60000)]
    public void OverlayAndCooldownDefaultsAndBounds(int value, int expected)
    {
        var defaults = new Policy(null);
        Assert.True(defaults.Overlay);
        Assert.Equal(5000, defaults.UserYieldCooldownMs);
        var custom = new Policy(new JsonObject
        {
            ["showOverlay"] = false,
            ["policy"] = new JsonObject { ["userYieldCooldownMs"] = value }
        });
        Assert.False(custom.Overlay);
        Assert.Equal(expected, custom.UserYieldCooldownMs);
    }

    [Theory]
    [InlineData(900, true)]
    [InlineData(901, false)]
    public void EscapeRequiresTwoDistinctPresses(int delay, bool expected)
    {
        var key = new DoubleEscape();
        Assert.False(key.Feed(0, true, true));
        Assert.False(key.Feed(400, true, true));
        Assert.False(key.Feed(500, false, true));
        Assert.Equal(expected, key.Feed(delay, true, true));
    }

    [Fact]
    public void InactiveAndInjectedEscapeDoNotArmOrTrigger()
    {
        var key = new DoubleEscape();
        Assert.False(key.Feed(0, true, false));
        Assert.False(key.Feed(1, false, false));
        Assert.False(key.Feed(2, true, true, injected: true));
        Assert.False(key.Feed(3, true, true));
        Assert.False(key.Feed(4, false, true, injected: true));
        Assert.False(key.Feed(5, true, true));
        Assert.False(key.Feed(6, false, true));
        Assert.False(key.Feed(7, true, false));
        Assert.False(key.Feed(8, false, true));
        Assert.False(key.Feed(9, true, true));
    }

    [Fact]
    public void MovementUsesCumulativeDistanceAndResetsOnInjection()
    {
        var filter = new MotionFilter();
        Assert.False(filter.Moved(Point.Empty, false, 0));
        Assert.False(filter.Moved(new Point(-3, 0), false, 1));
        Assert.True(filter.Moved(new Point(-3, 1), false, 2));
        Assert.False(filter.Moved(new Point(100, 50), true, 3));
        Assert.False(filter.Moved(new Point(101, 50), false, 4));
        Assert.True(filter.Moved(new Point(104, 50), false, 5));
    }

    [Theory]
    [InlineData(150, 0, false)]
    [InlineData(151, 0, true)]
    [InlineData(50, 4, true)]
    public void RestoreOnlySuppressesExactPointWithinDeadline(int delay, int x, bool moved)
    {
        var filter = new MotionFilter();
        filter.Moved(new Point(500, 0), true, 1);
        filter.ExpectRestore(Point.Empty, 50);
        Assert.Equal(moved, filter.Moved(new Point(x, 0), false, 50 + delay));
    }

    [Theory]
    [InlineData("gui_click")]
    [InlineData("gui_type")]
    [InlineData("gui_keys")]
    [InlineData("gui_scroll")]
    [InlineData("gui_drag")]
    [InlineData("gui_hover")]
    public void OnlyExplicitInputAndFocusRequireForeground(string tool)
    {
        Assert.True(Takeover.IsForeground(tool, new JsonObject { ["mode"] = "input" }));
        Assert.False(Takeover.IsForeground(tool, new JsonObject { ["mode"] = "auto" }));
        Assert.False(Takeover.IsForeground(tool, new JsonObject()));
        Assert.True(Takeover.IsForeground("gui_window", new JsonObject { ["action"] = "focus" }));
        Assert.False(Takeover.IsForeground("gui_window", new JsonObject { ["action"] = "move", ["mode"] = "input" }));
        Assert.False(Takeover.IsForeground("gui_launch", new JsonObject { ["mode"] = "input" }));
    }

    [Fact]
    public void UserTakesControlAndOnlyForegroundHasToWait()
    {
        var input = new Takeover(5000);
        input.Begin(10);
        Assert.True(input.Active);
        Assert.True(input.UserInput(100));
        Assert.True(input.Interrupted);
        Assert.False(input.Active);
        Assert.False(input.UserInput(110));
        input.End();
        var error = Assert.Throws<PilotException>(() => input.Begin(600));
        Assert.Equal("user_yielding", error.Code);
        Assert.Contains("4500 ms", error.Message);
        Assert.Equal(1, input.Remaining(5099));
        input.Begin(5100);
        Assert.True(input.Active);
        Assert.False(input.Interrupted);
        input.End();
        Assert.False(input.Active);
    }

    [Fact]
    public void RecentUserInputHasStrictThreeHundredMillisecondBoundary()
    {
        var input = new Takeover(5000);
        Assert.False(input.UserInput(100));
        Assert.Equal("user_yielding", Assert.Throws<PilotException>(() => input.Begin(399)).Code);
        Assert.Equal(5000, input.Remaining(399));
        var other = new Takeover(5000);
        other.UserInput(100);
        other.Begin(400);
        Assert.True(other.Active);
    }

    [Fact]
    public void CallerIsSafeForSingleLineBadge()
    {
        Assert.Null(Takeover.Caller(null));
        Assert.Null(Takeover.Caller(" []\t\r\n"));
        Assert.Equal("App:abcdef", Takeover.Caller(" [App:abc\u0000def]\u007f "));
        Assert.Equal(new string('x', 40), Takeover.Caller(new string('x', 41)));
    }

    [Fact]
    public void SystemIdleFallbackTriggersYieldAndClearYieldResetsState()
    {
        var input = new Takeover(5000);
        Assert.Equal("user_yielding", Assert.Throws<PilotException>(() => input.Begin(1000, 120)).Code);
        Assert.Equal(5000, input.Remaining(1000));
        input.ClearYield();
        Assert.Equal(0, input.Remaining(1000));
        input.Begin(1050, 500);
        Assert.True(input.Active);
    }
}
