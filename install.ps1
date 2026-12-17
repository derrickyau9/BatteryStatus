# Current-user installation only. No elevation, downloads or driver changes.
$ErrorActionPreference = 'Stop'
$appExe = Join-Path $PSScriptRoot 'bin\DerrickBatteryDesk.exe'
if (-not (Test-Path -LiteralPath $appExe)) { throw 'Run build.ps1 first.' }
$desktopPath = [Environment]::GetFolderPath('Desktop')
$shellObject = New-Object -ComObject WScript.Shell
$shortcutPath = Join-Path $desktopPath 'Battery Status.lnk'
$previous = Join-Path $desktopPath 'Derrick Battery Desk.lnk'
if (Test-Path -LiteralPath $shortcutPath) {
    if ($shellObject.CreateShortcut($shortcutPath).TargetPath -ne $appExe) { throw 'Battery Status shortcut already points to another installation.' }
} elseif ((Test-Path -LiteralPath $previous) -and $shellObject.CreateShortcut($previous).TargetPath -eq $appExe) {
    Rename-Item -LiteralPath $previous -NewName 'Battery Status.lnk'
}
$shortcut = $shellObject.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $appExe
$shortcut.Arguments = '--background'
$shortcut.WorkingDirectory = Split-Path -Parent $appExe
$shortcut.Description = 'Battery Status - Derrick Yao'
$shortcut.IconLocation = (Join-Path $PSScriptRoot 'assets\BatteryStatus.ico') + ',0'
$shortcut.Save()
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $runKey -Name 'DerrickBatteryDesk' -Value ('"' + $appExe + '" --background') -PropertyType String -Force | Out-Null
Write-Output "Desktop shortcut: $shortcutPath"
Write-Output 'Current-user login startup enabled. Disable with the checkbox inside the app.'
