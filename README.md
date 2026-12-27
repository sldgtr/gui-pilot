# GUI Pilot

[![CI](https://github.com/sldgtr/gui-pilot/actions/workflows/ci-release.yml/badge.svg)](https://github.com/sldgtr/gui-pilot/actions/workflows/ci-release.yml)

[简体中文](./README.zh-CN.md) · [Security](./SECURITY.md) · [Releases](https://github.com/sldgtr/gui-pilot/releases)

**Background Windows computer-use without hijacking your cursor.** Let an MCP client read a form, select a control or enter text while you work in another window. GUI Pilot starts with Windows UI Automation and window messages. Some apps ignore background input. A window capture can restore a minimized window.

![GUI Pilot off-focus Set-of-Mark UIA demo](./assets/demo.gif)

## Run from source with Node.js 20+ (no npm install required)

On Node.js 20, `cdp_targets` can list pages. For `cdp_snapshot` and `cdp_act`, run the bridge on Node.js 22+ with global `WebSocket` enabled.

~~~sh
git clone --depth 1 https://github.com/sldgtr/gui-pilot.git
cd gui-pilot
node bin/gui-pilot.mjs --help
~~~

## Quick start

Use a signed-in Windows x64 desktop (Windows 10 build 19041 or later) and Node.js 20+. The host bundles .NET 8. Preview the download and client configuration first.

```powershell
node bin/gui-pilot.mjs
```

Run these commands from the repository checkout. This previews all clients. GUI Pilot writes nothing until you pass `--apply`. To install for Codex, run the following as your regular desktop user.

```powershell
node bin/gui-pilot.mjs setup --harness codex --skill --download-host --apply
node bin/gui-pilot.mjs doctor
```

Restart the client and ask it to call `gui_status`, then `gui_windows`. Doctor checks the OS, local executable, authenticated health and configuration entries without starting the host. A configured entry alone cannot confirm a client connection.

### Choose a client

Use one `--harness` value or `all` (the default). Paths are relative to your home directory. Add `--skill` for Codex, Claude Code, Gemini CLI or OpenCode. Use `--config <path>` for a single custom JSON or TOML file.

| Client | Harness | Configuration |
| --- | --- | --- |
| Codex | `codex` | `.codex/config.toml` |
| Claude Code | `claude` | `.claude.json` |
| Cursor | `cursor` | `.cursor/mcp.json` |
| Windsurf | `windsurf` | `.codeium/windsurf/mcp_config.json` |
| Gemini CLI | `gemini` | `.gemini/settings.json` |
| OpenCode | `opencode` | `.config/opencode/opencode.json` |

For DSH, `--harness dsh` prints the profile-specific command and stdio settings. Install the native [DSH adapter](./adapters/dsh/README.en.md) manually or choose its MCP route. Enable only one. Codex can also load the repository plugin in [`.codex-plugin/plugin.json`](./.codex-plugin/plugin.json) with its bundled skill and local [MCP command](./.mcp.json). Run it from the plugin root and install the host separately for this route.

### What setup changes

- `install-host --apply` or `setup --download-host --apply` downloads a missing `%LOCALAPPDATA%\GuiPilot\app\host\GuiPilot.Host.exe` from the matching GitHub release. A 404 falls back to the latest stable release, which may be older. The installer checks HTTPS origins and verifies SHA256SUMS.txt when available. It preserves an existing executable and registers a new host as a limited interactive logon task named `GUI Pilot Host`.
- Setup copies the Node bridge into the program folder so clearing temporary caches is safe. Set `GUI_PILOT_HOME` to a dedicated program directory for a custom installation. Data stays under `%LOCALAPPDATA%\GuiPilot`. Review original files in `config-backups` before restoring. Complex TOML or JSON with comments may need manual editing.
- For offline setup, download the executable and adapter ZIP from [Releases](https://github.com/sldgtr/gui-pilot/releases). Keep the extracted folder and run `node scripts/setup-harness.mjs --harness codex --apply` there. From source, use a compatible .NET SDK and `powershell.exe -File .\scripts\install.ps1` to build and register the host, then configure clients. The source installer can replace an older installation.

## Target controls by reference

1. Choose a window by `target.hwnd` or `target.windowRef`. Call `gui_snapshot` for a Set-of-Mark view. Controls get short references such as `e1`, `e2`, through `eN`.
2. If the snapshot identifies Save as `e7`, call `gui_click` with the same target and `"ref": "e7"`. Verify with `gui_read` or a new snapshot. Refresh references when the UI changes.
3. Set `includeImage: false` when the element list is enough. This saves image tokens and avoids repeated pixel-coordinate guesses. Use OCR for custom drawing or CDP for an authorized local Chromium debugging session.

## Keep control

**Ctrl+Alt+Esc pauses or resumes.** Explicit `mode: "input"` or `gui_window` focus can take control. A visible overlay counts down for at least two seconds before a new foreground lease. The same identified caller and window can reuse it for 28 seconds after an action. Caller names are self-reported. Move the mouse or press a key to interrupt and yield for five seconds by default. Double-tap Esc during takeover to pause. Call `gui_release` to end control.

Set `allowForeground: false` per action, or merge this into `%LOCALAPPDATA%\GuiPilot\config.json` and restart the host.

```json
{ "showOverlay": true, "policy": { "allowForegroundInput": false, "userYieldCooldownMs": 5000 } }
```

Focus and pointer monitoring can miss brief changes. On `outcome_unknown`, inspect the result before retrying. Only connect trusted clients. For unfamiliar apps, check `workstation_status`, start Windows Sandbox with `workstation_start` and set `target.workstation` to `sandbox`. The guest has networking and a writable share. Keep private files outside mapped folders.

## Troubleshooting and removal

Check the listener at `127.0.0.1:38420`, the task executable, the client’s Node PATH and the user logs under `%LOCALAPPDATA%\GuiPilot`. Do not stop an unfamiliar listener. If registration fails, inspect PowerShell policy and task ownership before running the saved host manually.

To uninstall, remove client entries and copied skills, close clients to prevent auto-registration, verify the task path, then stop and unregister the matching task in Task Scheduler. Remove only the dedicated program directory. Review backups, screenshots and credentials before clearing user data.

[Architecture](./docs/DESIGN.md) · [Third-party notices](./THIRD_PARTY_NOTICES.md) · [MIT](./LICENSE)
