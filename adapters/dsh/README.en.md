# GUI Pilot for DSH

[中文](README.md) · MIT

This native Cordis bundle registers 23 Windows GUI, Chromium and Windows Sandbox tools. It requires no npm dependencies, MCP bridge or build step. **The Windows host is a separate download.**

On Node.js 20, `cdp_targets` can list pages. For `cdp_snapshot` and `cdp_act`, run the plugin on Node.js 22+ with global `WebSocket` enabled.

1. From [GUI Pilot releases](https://github.com/sldgtr/gui-pilot/releases), save `GuiPilot.Host.exe` under `%LOCALAPPDATA%\GuiPilot\app\host\` and start it in your signed-in Windows x64 session. Alternatively run `powershell.exe -File .\scripts\install.ps1` in the GUI Pilot source tree to register a logon task. The host bundles .NET 8.
2. Extract this plugin to a permanent directory. Substitute your profile and folder below and enable the bundle in Plugin Manager.

```powershell
dsh plugin --profile default add "C:\Tools\dsh-gui-pilot"
```

3. Call `gui_status`, select a window with `gui_windows`, then pass `target.hwnd` to `gui_snapshot`. Use fresh references for actions. If DSH cannot store an image attachment, inspect the screenshot path. Avoid enabling duplicate MCP tools.

The plugin checks `http://127.0.0.1:38420` with the current user's `%LOCALAPPDATA%\GuiPilot\token` and attempts to start the existing `GUI Pilot Host` task if offline. Check the tray and user logs. Sandbox needs the Windows Sandbox feature and standard host layout. Set `GUI_PILOT_HOME` for a custom install root.

Use trusted sessions only. Tools can read screens, send input, launch programs and run page scripts or sandbox commands. Protect screenshots and logs. Ctrl+Alt+Esc pauses or resumes the host. Run source tests with Node.js 24 and `node --test`.
