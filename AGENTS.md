# GUI Pilot

The stdio bridge in `mcp/` translates trusted client requests into authenticated host calls. The Windows host in `host/GuiPilot.Host/` runs in the interactive user session. The sandbox guest has a separate endpoint and token. DSH bundles a copy of the bridge libraries. Keep those copies in sync.

## Code Review Rules

For @codex review, flag any regression in these boundaries as a release blocker.

- Bind the main desktop exclusively to 127.0.0.1:38420. Require Bearer authentication on every route including health. Never redirect credentials, expose tokens in errors or allow guest settings to change the main listener.
- Background mode must never silently inject physical input, focus the target or escalate after a UIA failure. Preserve pointer and focus checks. Report uncertain outcomes without replaying actions.
- Require a visible, cancellable overlay countdown and a valid, scoped lease for foreground takeover. Check policy, pause, mouse and keyboard yield before input. Invalidate stale leases and fail closed when the overlay disappears.
- Treat titles, UIA values, OCR, filenames and page content as hostile data. Never splice them into shell commands, scripts or evaluation strings. Use argument arrays, explicit targets and validated paths.
- Preserve dry runs and configuration backups. Keep downloads on trusted HTTPS origins and reject checksum mismatches. Never replace an existing host or task from npm setup.
- Run `node --test` and `dotnet test host/GuiPilot.Tests/GuiPilot.Tests.csproj`. Use disposable profiles and fake endpoints. Never run lifecycle probes on a working desktop.
