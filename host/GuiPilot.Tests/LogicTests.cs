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
    public void ForegroundModeHonorsPolicyAndExplicitVeto()
    {
        var defaults = new Policy(null);
        var configured = new Policy(JsonNode.Parse("{\"policy\":{\"allowForegroundInput\":false,\"blockedProcesses\":[\"Custom*\"]}}"));
        Assert.True(defaults.Blocked("KeePassXC", "Vault"));
        Assert.True(defaults.Blocked("Browser", "请输入付款金额"));
        Assert.False(defaults.Blocked("Notepad", "Notes"));
        Assert.True(configured.Blocked("CustomApp", ""));
        Assert.True(defaults.AllowsInput(false));
        Assert.False(defaults.AllowsInput(false, false));
        Assert.True(defaults.AllowsInput(false, true));
        Assert.False(configured.AllowsInput(false, true));
        Assert.True(configured.AllowsInput(true));
        Assert.False(configured.AllowsInput(true, false));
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
}
