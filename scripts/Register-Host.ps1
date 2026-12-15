param(
    [Parameter(Mandatory)][string]$HostExecutable,
    [switch]$Start
)
$ErrorActionPreference = 'Stop'
$hostPath = (Get-Item -LiteralPath $HostExecutable).FullName
$taskName = 'T3 GUI Pilot Host'
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $hostPath -WorkingDirectory ([IO.Path]::GetDirectoryName($hostPath))
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$task = Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Trigger $trigger -Settings $settings -Force
if ($Start) { Start-ScheduledTask -TaskName $taskName }
$task
