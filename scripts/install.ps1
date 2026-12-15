[CmdletBinding()]
param(
    [string]$InstallRoot = $(if ($env:GUI_PILOT_HOME) { $env:GUI_PILOT_HOME } elseif ($env:GUI_PILOT_INSTALL_ROOT) { $env:GUI_PILOT_INSTALL_ROOT } else { Join-Path $env:LOCALAPPDATA 'GuiPilot\app' }),
    [switch]$InstallSkill
)
$ErrorActionPreference = 'Stop'
$InstallRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallRoot)
$source = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $source '.artifacts\publish'
$taskName = 'T3 GUI Pilot Host'
dotnet publish (Join-Path $source 'host\GuiPilot.Host') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
$folder = Join-Path $InstallRoot 'host'
$null = New-Item -ItemType Directory -Force -Path $folder,(Join-Path $InstallRoot 'mcp'),(Join-Path $InstallRoot 'scripts')
$destination = Join-Path $folder 'GuiPilot.Host.exe'
$published = Join-Path $stage 'GuiPilot.Host.exe'
if (Test-Path -LiteralPath $destination) {
    if ((Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $published).Hash) {
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($task -and $task.State -eq 'Running' -and $task.Actions.Execute -eq $destination) {
            Stop-ScheduledTask -TaskName $taskName
            $until = [DateTime]::UtcNow.AddSeconds(10)
            while ([DateTime]::UtcNow -lt $until) {
                try {
                    $handle = [IO.File]::Open($destination, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::None)
                    $handle.Dispose()
                    break
                } catch [IO.IOException] { Start-Sleep -Milliseconds 200 }
            }
        }
        try {
            Copy-Item -LiteralPath $published -Destination $destination -Force
        } catch {
            if ($task -and $task.Actions.Execute -eq $destination) { Start-ScheduledTask -TaskName $taskName }
            throw
        }
    }
} else {
    Copy-Item -LiteralPath $published -Destination $destination
}
Copy-Item -LiteralPath (Join-Path $source 'mcp\server.mjs') -Destination (Join-Path $InstallRoot 'mcp') -Force
Copy-Item -LiteralPath (Join-Path $source 'mcp\lib') -Destination (Join-Path $InstallRoot 'mcp') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Enable-Workstation.ps1') -Destination (Join-Path $InstallRoot 'scripts') -Force
if ($InstallSkill) {
    $skillFolder = Join-Path $InstallRoot 'skill\gui-pilot'
    $null = New-Item -ItemType Directory -Path $skillFolder -Force
    Copy-Item -LiteralPath (Join-Path $source 'skill\gui-pilot\SKILL.md') -Destination $skillFolder -Force
}
& (Join-Path $PSScriptRoot 'Register-Host.ps1') -HostExecutable $destination -Start | Out-Null
$tokenPath = Join-Path $env:LOCALAPPDATA 'GuiPilot\token'
$until = [DateTime]::UtcNow.AddSeconds(15)
while ([DateTime]::UtcNow -lt $until) {
    if (Test-Path -LiteralPath $tokenPath) {
        try {
            $token = (Get-Content -Raw -LiteralPath $tokenPath).Trim()
            $health = Invoke-RestMethod 'http://127.0.0.1:38420/health' -Headers @{ Authorization = "Bearer $token" } -TimeoutSec 1
            if ($health.host -eq 't3-gui-pilot') {
                Write-Output "Installed $destination"
                Write-Output "Healthy PID $($health.pid) via task $taskName"
                return
            }
        } catch { }
    }
    Start-Sleep -Milliseconds 250
}
throw "Host health check failed. See $env:LOCALAPPDATA\GuiPilot\logs"
