# Security policy

GUI Pilot grants a trusted MCP client the ability to inspect windows, capture private information, launch programs and act with the signed-in user's privileges. A limited interactive task offers no protection against malicious clients with the same account. Elevated windows may deny access. Never run the host as administrator to work around this.

The main listener is fixed at `127.0.0.1:38420`. All requests require the Bearer token in `%LOCALAPPDATA%\GuiPilot\token`. Protect this file, configuration, logs, screenshots and backup copies. A custom program root does not relocate this data. Do not forward the port. Restrict Chromium debugging to trusted local processes.

**Press Ctrl+Alt+Esc to pause or resume.** During takeover, double-tap Esc or click Stop to pause. Moving the mouse or pressing a key yields control. For a persistent background-only policy set `policy.allowForegroundInput` to false in the user configuration and restart the host. Pause cannot undo a completed action. Stop connected clients and exit the tray app if you suspect misuse.

Use Windows Sandbox for unfamiliar applications. Networking is enabled and the guest listens on all guest interfaces with a separate token. The writable share carries the endpoint and guest token. Keep secrets outside mapped folders and use a trusted network. The guest can execute commands via `workstation_exec`. Review the [mapping details](./docs/DESIGN.md) before connecting.

## Reporting a vulnerability

Use [GitHub private vulnerability reporting](https://github.com/sldgtr/gui-pilot/security/advisories/new). If unavailable, open a public issue requesting a private contact without disclosing exploit details. Include versions, impact and minimal reproduction steps using synthetic data in the private report. Remove credentials, personal paths, window contents and screenshots.
