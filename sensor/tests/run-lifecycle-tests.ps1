# Run from any working directory:
#   & '<project>\sensor\tests\run-lifecycle-tests.ps1'
# Requires Windows and the installed .NET Framework 4.x compiler; no downloads.
# Only SensorProgram.cs and LifecycleTests.cs are compiled. The latter replaces
# PowerNative, BatteryDevice, MsiBatteryReader, and MsiSensorBridge with fakes.
# No real EC/WMI reader is linked or called; no ProgramData file is touched.
# The test executable is deliberately named DerrickBatteryDesk.exe so the
# sampler's existing process-presence check sees this test process itself.
# SensorContext is constructed without its NativeWindow constructor, so tests
# simulate power events without changing actual display or sleep state.

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sensorSource = Join-Path $projectRoot 'sensor\SensorProgram.cs'
$testSource = Join-Path $PSScriptRoot 'LifecycleTests.cs'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The .NET Framework x64 compiler was not found.' }

$testOutput = Join-Path ([IO.Path]::GetTempPath()) ('BatteryDeskSensorTests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testOutput | Out-Null
$executable = Join-Path $testOutput 'DerrickBatteryDesk.exe'
$evidence = Join-Path $projectRoot 'artifacts\sensor-lifecycle-tests-v1.3.txt'
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($evidence)) | Out-Null
$log = @(
    'Battery Status sensor helper lifecycle tests (v1.3)',
    ('TestedUtc: ' + [DateTime]::UtcNow.ToString('o')),
    'Hardware access: fake sources only; no EC, WMI, power configuration, or ProgramData access.',
    ('SensorProgram.cs SHA256: ' + (Get-FileHash -LiteralPath $sensorSource -Algorithm SHA256).Hash),
    ('LifecycleTests.cs SHA256: ' + (Get-FileHash -LiteralPath $testSource -Algorithm SHA256).Hash),
    ('Compiler: ' + $compiler),
    ('Isolated test output: ' + $testOutput),
    'Compile: csc /target:exe /main:DerrickBatteryDesk.LifecycleTests /platform:x64 /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll SensorProgram.cs LifecycleTests.cs',
    ''
)

$compileOutput = @(& $compiler /nologo /target:exe /main:DerrickBatteryDesk.LifecycleTests /platform:x64 /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll "/out:$executable" $sensorSource $testSource 2>&1)
$compileExit = $LASTEXITCODE
$log += $compileOutput | ForEach-Object { $_.ToString() }
if ($compileExit -ne 0) {
    $log += 'RESULT: COMPILATION FAILED'
    [IO.File]::WriteAllLines($evidence, [string[]]$log)
    throw "Lifecycle test compilation failed ($compileExit)."
}

$testLines = @(& $executable 2>&1 | ForEach-Object { $_.ToString() })
$testExit = $LASTEXITCODE
$log += $testLines
$passCount = @($testLines | Where-Object { $_ -like 'PASS *' }).Count
$succeeded = $testExit -eq 0 -and $passCount -eq 17
$log += ''
$log += ('RESULT: ' + $(if ($succeeded) { 'PASS' } else { 'FAIL' }) + ' (' + $passCount + '/17 checks; exit ' + $testExit + ')')
[IO.File]::WriteAllLines($evidence, [string[]]$log)
$testLines | Write-Output
Write-Output "Evidence: $evidence"
if (-not $succeeded) { throw "Lifecycle tests failed: $passCount/17 checks, exit $testExit." }
