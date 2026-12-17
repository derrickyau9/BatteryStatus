param(
    [Parameter(Mandatory=$true)][string]$SourceHelper,
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory=$true)][string]$ReportPath
)
$ErrorActionPreference='Stop'
$report=[ordered]@{Success=$false;Error=$null;Task='Derrick Battery Desk MSI Sensor';InstalledUtc=[DateTime]::UtcNow.ToString('O')}
try {
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=New-Object Security.Principal.WindowsPrincipal($identity)
    if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Administrator approval is required.' }
    $source=(Resolve-Path -LiteralPath $SourceHelper).Path
    if((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Candidate helper hash does not match the reviewed build.' }
    $programDir=Join-Path $env:ProgramFiles 'DerrickBatteryDeskSensor'
    $dataDir=Join-Path $env:ProgramData 'DerrickBatteryDeskSensor'
    $exe=Join-Path $programDir 'BatteryDesk.Sensor.exe'
    $taskName='Derrick Battery Desk MSI Sensor'
    foreach($folder in @($programDir,$dataDir)) {
        if(Test-Path -LiteralPath $folder) {
            $unexpected=@(Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Name -notin @('BatteryDesk.Sensor.exe','installation.json','sensor.json','sensor.json.tmp') })
            if($unexpected.Count) { throw ('Install directory has unrelated files: '+$folder) }
        }
    }
    if(Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $taskName }
    foreach($process in @(Get-Process -Name 'BatteryDesk.Sensor' -ErrorAction SilentlyContinue)) {
        if($process.Path -eq $exe) { Stop-Process -Id $process.Id; $process.WaitForExit(5000) | Out-Null }
    }
    # Normal users can read the sensor output and execute the helper, but cannot
    # replace elevated code, tamper with sensor readings, or submit commands.
    foreach($folder in @($programDir,$dataDir)) {
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        $acl=New-Object Security.AccessControl.DirectorySecurity
        $acl.SetAccessRuleProtection($true,$false)
        $admins=New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')
        $system=New-Object Security.Principal.SecurityIdentifier('S-1-5-18')
        $users=New-Object Security.Principal.SecurityIdentifier('S-1-5-32-545')
        $acl.SetOwner($admins)
        foreach($sid in @($admins,$system)) {
            $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow')))
        }
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($users,'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow')))
        Set-Acl -LiteralPath $folder -AclObject $acl
    }
    Copy-Item -LiteralPath $source -Destination $exe -Force
    if((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Installed helper hash verification failed.' }
    $action=New-ScheduledTaskAction -Execute $exe -WorkingDirectory $programDir
    $trigger=New-ScheduledTaskTrigger -AtLogOn -User $identity.User.Value
    $taskPrincipal=New-ScheduledTaskPrincipal -UserId $identity.User.Value -LogonType Interactive -RunLevel Highest
    $settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    $task=New-ScheduledTask -Action $action -Trigger $trigger -Principal $taskPrincipal -Settings $settings -Description 'Read-only MSI battery current and voltage for Battery Status; pauses on display-off/suspend. No command interface.'
    Register-ScheduledTask -TaskName $taskName -InputObject $task -Force | Out-Null
    $report.HelperPath=$exe
    $report.DataPath=Join-Path $dataDir 'sensor.json'
    $report.Sha256=$ExpectedSha256
    $report.UserSid=$identity.User.Value
    $report.Success=$true
    $report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $programDir 'installation.json') -Encoding UTF8
    Start-ScheduledTask -TaskName $taskName
} catch { $report.Success=$false; $report.Error=$_.Exception.Message }
$report | ConvertTo-Json | Set-Content -LiteralPath $ReportPath -Encoding UTF8
if(-not $report.Success) { exit 1 }
