using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace GuiPilot.Tests;

[CollectionDefinition("Isolated UI", DisableParallelization = true)]
public sealed class IsolatedUiCollection { }

[Collection("Isolated UI")]
public class SafetyTests
{
    [Fact]
    public void SameIdentifiedLeaseOnly()
    {
        var input = new Takeover(5000);
        bool Warn(int now, string caller, int hwnd, int pid = 6)
        {
            var warning = input.StartAction(now, 500, caller, 0, (IntPtr)hwnd, pid);
            input.Finish(now + 1, 1000);
            return warning;
        }
        Assert.True(Warn(0, "A", 1));
        Assert.False(Warn(5, "A", 1));
        Assert.True(Warn(8, "B", 1));
        Assert.True(Warn(10, "B", 2));
        Assert.True(Warn(15, "B", 2, 9));
        Assert.True(Warn(20, null, 2));
        Assert.True(Warn(22, null, 2));
        Assert.True(Warn(25, "A", 1));
        Assert.True(Warn(1026, "A", 1));
        input.End();
        Assert.True(Warn(1110, "A", 1));
    }

    [Fact]
    public void MovementAndAlertRevoke()
    {
        var f = new MotionFilter();
        Assert.False(f.Moved(new Point(1,2), true, 100, true));
        Assert.True(f.Moved(new Point(2,2), false, 101, true));
        var a = new Takeover(5000);
        a.Begin(5);
        a.Cooldown(105);
        Assert.False(a.Active);
        Assert.Equal("user_yielding", Assert.Throws<PilotException>(() => a.Begin(200)).Code);
        Assert.True(a.StartAction(5105, 600, "B", 0, (IntPtr)5, 12));
        Assert.True(a.UserInput(5110));
        Assert.False(a.Active);
        Assert.False(new Policy(new JsonObject { ["showOverlay"]=false }).Overlay);
    }

    [Fact]
    public void IsolatedCountdownAndPhysicalInterruption()
    {
        // This test creates actual WPF layers but never injects input. Only run on an isolated desktop.
        if (Environment.GetEnvironmentVariable("GUIPILOT_ISOLATED_DESKTOP") != "1") return;
        Exception failure = null;
        var ui = new Thread(() =>
        {
            try
            {
                var settings = new Settings(false, IPAddress.Loopback, 0, Path.GetTempPath(), "", null, false, new Policy(null));
                var pilot = new Pilot(settings) { Healthy = true };
                using var receiver = new Tray.Receiver(() => { });
                using var overlay = new Overlay(pilot);
                void Run(bool interrupt)
                {
                    pilot.Input.Begin(Environment.TickCount64, 999, "TEST");
                    var n = new Notice(receiver.Handle, "Test", "gui_click", "TEST", true, Warn:true);
                    var sw = Stopwatch.StartNew();
                    var run = Task.Run(() => Tray.RequireWarning(pilot, settings, receiver, overlay, n));
                    bool visible = false;
                    while (!run.IsCompleted && sw.ElapsedMilliseconds < 4800)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        visible |= overlay.ForegroundVisible;
                        if (interrupt && visible && sw.ElapsedMilliseconds > 260) pilot.UserInput(Environment.TickCount64);
                        Thread.Sleep(5);
                    }
                    Assert.True(run.IsCompleted);
                    if (!interrupt)
                    {
                        run.GetAwaiter().GetResult();
                        Assert.True(visible && sw.ElapsedMilliseconds >= 2000);
                        pilot.Input.End();
                    }
                    else
                    {
                        Assert.Equal("user_yielding",Assert.Throws<PilotException>(() => run.GetAwaiter().GetResult()).Code);
                        Assert.False(pilot.ForegroundActive);
                        Assert.True(sw.ElapsedMilliseconds < 1900);
                    }
                    overlay.Refresh();
                }
                Run(false);
                pilot.Input.Begin(Environment.TickCount64, 999, "TEST");
                var target = new Notice(receiver.Handle, "Test", "gui_click", "TEST", true, Warn:true);
                var blocked = Task.Run(() => Tray.RequireWarning(pilot, settings, receiver, overlay, target));
                using (var cover = new System.Windows.Forms.Form {
                    TopMost = true, ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Bounds = System.Windows.Forms.Screen.FromHandle(receiver.Handle).WorkingArea })
                {
                    var wait = Stopwatch.StartNew();
                    while (!blocked.IsCompleted && wait.ElapsedMilliseconds < 3600)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        if (!cover.Visible && overlay.ControlsVisible && wait.ElapsedMilliseconds > 250)
                            cover.Show();
                        Thread.Sleep(5);
                    }
                    Assert.True(cover.Visible && blocked.IsCompleted);
                    Assert.Equal("unavailable", Assert.Throws<PilotException>(() => blocked.GetAwaiter().GetResult()).Code);
                    Assert.False(pilot.ForegroundActive);
                }
                overlay.Refresh();
                Run(true);
            }
            catch (Exception ex) { failure = ex; }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        Assert.True(ui.Join(12000));
        Assert.Null(failure);
    }

    [Fact]
    public async Task IsolatedEditStaysInBackground()
    {
        if (Environment.GetEnvironmentVariable("GUIPILOT_ISOLATED_DESKTOP") != "1") return;
        var ready = new TaskCompletionSource<(IntPtr hwnd, Action close)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() =>
        {
            using var form = new System.Windows.Forms.Form { Text = "Test background edit" };
            using var edit = new System.Windows.Forms.TextBox { Name = "field", AccessibleName = "Field" };
            form.Controls.Add(edit);
            using var other = new System.Windows.Forms.Form { Text = "Original" };
            form.Shown += (_, _) => {
                other.Show();
                other.Activate();
                ready.TrySetResult((form.Handle, () => form.BeginInvoke(new Action(form.Close))));
            };
            System.Windows.Forms.Application.Run(form);
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        var (hwnd, close) = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new Settings(false, IPAddress.Loopback, 0, folder, "", null, false, new Policy(null));
            var pilot = new Pilot(settings) { Healthy = true };
            var initial = Native.GetForegroundWindow();
            Assert.NotEqual(hwnd, initial);
            var result = await pilot.Call("gui_type", new JsonObject {
                ["target"] = new JsonObject { ["hwnd"] = hwnd.ToInt64() },
                ["selector"] = new JsonObject { ["name"] = "Field", ["controlType"] = "Edit" },
                ["text"] = "Aurora", ["allowForeground"] = false
            }, CancellationToken.None);
            var output = System.Text.Json.JsonSerializer.SerializeToNode(result, Json.Options);
            Assert.Equal("wm_settext", output["method"].GetValue<string>());
            Assert.True(output["verified"].GetValue<bool>());
            Assert.Equal(initial,Native.GetForegroundWindow());
            Assert.False(pilot.ForegroundActive);
        }
        finally
        {
            close();
            ui.Join(2000);
            if (Directory.Exists(folder)) Directory.Delete(folder,true);
        }
    }
}
