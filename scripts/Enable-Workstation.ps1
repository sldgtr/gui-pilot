#Requires -RunAsAdministrator
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$featureName = 'Containers-DisposableClientVM'
$feature = Get-WindowsOptionalFeature -Online -FeatureName $featureName
if ($feature.State -eq 'Enabled') {
    Write-Output 'Windows Sandbox is already enabled.'
    return
}
$result = Enable-WindowsOptionalFeature -Online -FeatureName $featureName -All -NoRestart
$result
if ($result.RestartNeeded) { Write-Output 'Restart Windows when convenient, then rerun workstation_status.' }
