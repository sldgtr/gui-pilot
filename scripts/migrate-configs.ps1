[CmdletBinding()]
param(
    [string]$InstallRoot,
    [string]$Config,
    [switch]$T3,
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
$arguments = @(Join-Path $PSScriptRoot 'migrate-configs.mjs')
if ($InstallRoot) { $arguments += @('--install-root', $InstallRoot) }
if ($Config) { $arguments += @('--config', $Config) }
if ($T3) { $arguments += '--t3' }
if ($Apply) { $arguments += '--apply' }
& node @arguments
if ($LASTEXITCODE -ne 0) { throw "Migration failed ($LASTEXITCODE)" }
