param(
    [ValidateSet('codex','claude','opencode','cursor','windsurf','gemini','dsh','all')]
    [string]$Harness = 'all',
    [string]$Config, [string]$InstallRoot, [switch]$Apply, [switch]$Skill
)
$cli = @('--harness', $Harness)
if ($Config) { $cli += @('--config', $Config) }
if ($InstallRoot) { $cli += @('--install-root', $InstallRoot) }
if ($Apply) { $cli += '--apply' }
if ($Skill) { $cli += '--skill' }
& node (Join-Path $PSScriptRoot 'setup-harness.mjs') @cli
exit $LASTEXITCODE
