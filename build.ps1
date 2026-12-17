param([switch]$TestNpu, [string]$OutputDirectory, [switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
if ($BuildOnly -and $TestNpu) { throw 'Choose either -BuildOnly or -TestNpu.' }
$projectRoot = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outDir = if($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $projectRoot 'bin' }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
& "$projectRoot\native\Build-Orbit.ps1" -OutputDirectory $outDir
$sourcesArgs=@('/reference:System.Management.dll',"/resource:$projectRoot\assets\p16\Orbit.bin.gz,P16.Orbit.gz")
$sourcesArgs += "/resource:$projectRoot\assets\BatteryStatus.ico,BatteryStatus.ico"
$sourcesArgs += "/resource:$projectRoot\assets\BatteryStatus.frames,BatteryStatus.frames"
foreach ($name in 'Cutaway','Standby','Internal','Exterior') {
    $sourcesArgs += "/resource:$projectRoot\assets\p16\$name.png,P16.$name.png"
}
foreach ($name in 'Bolt','Battery','Apps','Settings','Clock','Average','Over','Rated') {
    $sourcesArgs += "/resource:$projectRoot\assets\symbols\$name.png,Symbols.$name.png"
}
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warn:4 "/win32icon:$projectRoot\assets\BatteryStatus.ico" "/win32manifest:$projectRoot\app.manifest" "/out:$outDir\DerrickBatteryDesk.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll $sourcesArgs $sources
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
$sensorSources = @('sensor\SensorProgram.cs','src\Ui.cs','src\Power.cs','src\BatteryDevice.cs','src\MsiBatteryReader.cs','src\MsiSensorBridge.cs') | ForEach-Object { Join-Path $projectRoot $_ }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warn:4 "/out:$outDir\BatteryDesk.Sensor.exe" /reference:System.Windows.Forms.dll /reference:System.Management.dll /reference:System.Web.Extensions.dll $sensorSources
if ($LASTEXITCODE -ne 0) { throw 'Sensor helper build failed.' }
$testSources = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'tests') -Filter '*.cs' | ForEach-Object FullName)
& $compiler /nologo /target:exe /main:Tests /platform:x64 /optimize+ /codepage:65001 "/win32manifest:$projectRoot\app.manifest" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll $sourcesArgs "/out:$outDir\BatteryDesk.Tests.exe" $sources $testSources
if ($LASTEXITCODE -ne 0) { throw 'Tests build failed.' }
if ($BuildOnly) { Write-Output "Built: $outDir\DerrickBatteryDesk.exe"; return }
$oldTestNpu = $env:BATTERY_DESK_TEST_NPU
try {
    $env:BATTERY_DESK_TEST_NPU = if ($TestNpu) { '1' } else { '0' }
    if ($TestNpu) {
        & "$projectRoot\runtime\model-env\Scripts\python.exe" "$projectRoot\model\create_integration_fixture.py"
        if ($LASTEXITCODE -ne 0) { throw 'Could not create isolated NPU test fixture.' }
    }
    & "$outDir\BatteryDesk.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
} finally { $env:BATTERY_DESK_TEST_NPU = $oldTestNpu }
Write-Output "Built: $outDir\DerrickBatteryDesk.exe"
