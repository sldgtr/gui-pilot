# Verification

Run from the source root on Windows with .NET SDK 6.0.428 and Node.js 24.15.0.

```powershell
dotnet test host/GuiPilot.Tests/GuiPilot.Tests.csproj
node --test scripts/*.test.mjs adapters/dsh/tests/*.test.mjs
node scripts/package-adapters.mjs
Get-ChildItem mcp,scripts,adapters -Recurse -Filter *.mjs | ForEach-Object {
    node --check $_.FullName
    if ($LASTEXITCODE) { throw $_.FullName }
}
dotnet publish host/GuiPilot.Host/GuiPilot.Host.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o .artifacts/publish
```

The source release passed 11 host tests, two workstation tests, isolated setup tests, JavaScript syntax checks and the single-file publish. These checks cover policy decisions, port constraints, generated Sandbox mappings, screenshot paths and configuration changes. They do not verify a live desktop.

## Interactive checks

Use a disposable Windows session. Install first, connect a client and verify `gui_status`, window discovery, snapshots, pause and resume. Minimize a disposable window, confirm its state, then request close and check for a prompt or disappearance.

`node scripts/e2e.mjs` is an optional, disruptive integration harness. It cycles the installed task, launches and closes desktop applications, uses Edge and Calculator, and binds test ports 38421 and 9333. Its sandbox routing test uses a loopback fixture. Real Windows Sandbox startup, interactive input and client integration require separate validation.
