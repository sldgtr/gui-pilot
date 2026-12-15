param(
    [ValidateSet('state','cover','image','parent','cold','cleanup','calculator','focus')][string]$Mode,
    [string]$Value,
    [int]$ProcessId,
    [int]$ParentProcessId,
    [string]$InstallRoot = $(if ($env:GUI_PILOT_HOME) { $env:GUI_PILOT_HOME } elseif ($env:GUI_PILOT_INSTALL_ROOT) { $env:GUI_PILOT_INSTALL_ROOT } else { Join-Path $env:LOCALAPPDATA 'GuiPilot\app' })
)
$ErrorActionPreference = 'Stop'

if ($Mode -eq 'calculator') {
    $package = Get-AppxPackage -Name 'Microsoft.WindowsCalculator'
    @{ installed = [bool]$package; version = [string]$package.Version } | ConvertTo-Json -Compress
    return
}
if ($Mode -eq 'parent') {
    $proc = Get-CimInstance Win32_Process -Filter "ProcessId=$ProcessId"
    $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$($proc.ParentProcessId)"
    [ordered]@{ name = $proc.Name; pid = $proc.ProcessId; parent = $proc.ParentProcessId; parentName = $parent.Name;
        session = $proc.SessionId } | ConvertTo-Json -Compress
    return
}
if ($Mode -eq 'cold') {
    $task = Get-ScheduledTask -TaskName 'T3 GUI Pilot Host'
    $expected = Join-Path $InstallRoot 'host\GuiPilot.Host.exe'
    if ($task.Actions.Execute -ne $expected -or $task.Actions.Arguments -match 'test-hooks') { throw 'Unexpected scheduled task' }
    if ($task.State -eq 'Running') { Stop-ScheduledTask -InputObject $task }
    $proc = Get-CimInstance Win32_Process -Filter "Name='GuiPilot.Host.exe'" | Where-Object {
        $_.ExecutablePath -eq $expected -and $_.CommandLine -notmatch '--mode sandbox'
    }
    if ($proc) { $proc | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue } }
    exit
}
if ($Mode -eq 'cleanup') {
    $scope = Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" | Where-Object {
        $_.CommandLine -and $_.CommandLine.Contains($Value)
    }
    $scope | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
    exit
}

Add-Type -AssemblyName System.Drawing,System.Windows.Forms
$source = @"
using System;
using System.Runtime.InteropServices;
public static class GuiPilotProbe {
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X,Y; }
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32")] public static extern bool AttachThreadInput(uint source, uint target, bool attach);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("user32")] public static extern bool PeekMessage(IntPtr message, IntPtr window, uint min, uint max, uint remove);
    public static bool Focus(long handle) {
        var hwnd = new IntPtr(handle);
        if (SetForegroundWindow(hwnd)) return true;
        var current = GetCurrentThreadId();
        int pid;
        var active = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        var previous = Marshal.AllocHGlobal(64);
        try { PeekMessage(previous, IntPtr.Zero, 0, 0, 0); }
        finally { Marshal.FreeHGlobal(previous); }
        var attached = active != 0 && active != current && AttachThreadInput(current, active, true);
        try { BringWindowToTop(hwnd); SetForegroundWindow(hwnd); return GetForegroundWindow() == hwnd; }
        finally { if (attached) AttachThreadInput(current, active, false); }
    }
    [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    public delegate bool Enumerate(IntPtr hwnd, IntPtr state);
    [DllImport("user32")] public static extern bool EnumWindows(Enumerate call, IntPtr state);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int size);
    public static int[] ZOrder(long target, long cover) {
        int index = 0, foundTarget = -1, foundCover = -1;
        EnumWindows((window,state) => {
            if (window.ToInt64() == target) foundTarget = index;
            if (window.ToInt64() == cover) foundCover = index;
            index++;
            return foundTarget < 0 || foundCover < 0;
        }, IntPtr.Zero);
        return new[] { foundTarget, foundCover };
    }
}
"@
Add-Type -TypeDefinition $source
$null = [GuiPilotProbe]::SetProcessDpiAwarenessContext([IntPtr]::new(-4))
switch ($Mode) {
    'focus' { @{ focused=[GuiPilotProbe]::Focus([long]$Value) } | ConvertTo-Json -Compress }
    'state' {
        $pt = New-Object GuiPilotProbe+Point
        $null = [GuiPilotProbe]::GetCursorPos([ref]$pt)
        $order = @(-1,-1)
        if ($Value -and $ProcessId) { $order = [GuiPilotProbe]::ZOrder([long]$Value,$ProcessId) }
        $front=[GuiPilotProbe]::GetForegroundWindow()
        $frontPid=0
        $null=[GuiPilotProbe]::GetWindowThreadProcessId($front,[ref]$frontPid)
        $frontClass=[Text.StringBuilder]::new(256)
        $null=[GuiPilotProbe]::GetClassName($front,$frontClass,256)
        $proc=Get-Process -Id $frontPid -ErrorAction SilentlyContinue
        @{ foreground = $front.ToInt64(); x = $pt.X; y = $pt.Y; order=$order; above=($order[1] -ge 0 -and $order[0] -gt $order[1]);
            foregroundProcess=$proc.ProcessName; foregroundClass=$frontClass.ToString(); clipboard=[GuiPilotProbe]::GetClipboardSequenceNumber() } |
            ConvertTo-Json -Compress
    }
    'cover' {
        $form = New-Object Windows.Forms.Form
        $form.Text = 'GuiPilot E2E cover ' + $Value
        $form.StartPosition = 'Manual'
        $form.SetBounds(60,60,1000,760)
        $form.BackColor = [Drawing.Color]::MidnightBlue
        $label = New-Object Windows.Forms.Label
        $label.AutoSize = $true
        $label.ForeColor = [Drawing.Color]::White
        $label.Text = 'GUI Pilot disposable test window'
        $form.Controls.Add($label)
        $form.Add_Shown({ $form.Activate(); $null = [GuiPilotProbe]::Focus($form.Handle.ToInt64()) })
        [Windows.Forms.Application]::Run($form)
    }
    'image' {
        $bitmap = New-Object Drawing.Bitmap($Value)
        try {
            $positive=0; $red=0; $bins=[Collections.Generic.HashSet[int]]::new()
            $step = [Math]::Max(1, [int]([Math]::Min($bitmap.Width, $bitmap.Height) / 110))
            for ($x=0; $x -lt $bitmap.Width; $x += $step) {
                for ($y=0; $y -lt $bitmap.Height; $y += $step) {
                    $color = $bitmap.GetPixel($x,$y)
                    if ($color.R -gt 15 -or $color.G -gt 15 -or $color.B -gt 15) { $positive++ }
                    if ($color.R -gt 135 -and $color.G -lt 70 -and $color.B -lt 80) { $red++ }
                    $null = $bins.Add($color.ToArgb())
                }
            }
            @{ width=$bitmap.Width; height=$bitmap.Height; positive=$positive; red=$red; colors=$bins.Count } | ConvertTo-Json -Compress
        } finally { $bitmap.Dispose() }
    }
}
