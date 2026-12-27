# Architecture

## Desktop session

Each MCP client launches `mcp/server.mjs` over stdio. The bridge resolves the executable from a configured install root, the adjacent host folder or the default user installation and checks the authenticated loopback health endpoint. If needed, it starts the logon task, attempts registration if the task cannot run, and falls back to Explorer. Both registration paths use the current interactive user at `Limited` level. Elevated applications may deny access.

The desktop host accepts only `127.0.0.1:38420`. The program directory defaults to `%LOCALAPPDATA%\GuiPilot\app`. The token, configuration, logs, shots and configuration backups live separately under `%LOCALAPPDATA%\GuiPilot`, including when the program directory is overridden.

## Actions

UI Automation and window messages are the default. A window screenshot can restore a minimized target. Background support varies by application. A successful `minimize` queues `SW_SHOWMINNOACTIVE` and `close` posts `WM_CLOSE`. Neither guarantees the resulting state.

Explicit `mode: "input"` and `gui_window` action `focus` allow foreground use unless the caller sets `allowForeground: false`. On the main desktop, `policy.allowForegroundInput` also has to be enabled (default true). The sandbox ignores that local policy switch but respects the caller veto. The legacy `desktop_click` adapter selects physical input only with `allowForeground: true`. The pause hotkey defaults to Ctrl+Alt+Esc.

For Chromium targets with local debugging enabled, use `cdp_targets`, `cdp_snapshot` and `cdp_act`. Treat access to the debugging port as privileged.

## Optional workstation

Use `workstation_status` to check Windows Sandbox availability. An administrator can enable Windows Sandbox in Windows Features. The source tree, npm bridge and offline MCP bundles also include an optional `scripts/Enable-Workstation.ps1` at the package root. Review it before running it as administrator. Enabling the Windows feature may require a reboot.

`workstation_start` generates a Windows Sandbox configuration. It maps the program folder read-only to `C:\GuiPilot`, the workstation share read-write to `C:\Share` and an existing `%LOCALAPPDATA%\GuiPilot\apps` read-only to `C:\Apps`. Keep private data outside mapped folders. Networking is enabled. Clipboard, microphone and video input redirection are disabled.

The guest bootstrap opens TCP 38420 inside the guest and starts a separate bearer-authenticated host on all guest interfaces. Its endpoint announcement and guest token use the share. Only sandbox mode supports alternate bind addresses and ports. Use `target.workstation: "sandbox"` for desktop actions there. `workstation_exec` can run commands inside the guest. Only use trusted networks and mappings.
