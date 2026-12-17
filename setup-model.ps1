param([Parameter(Mandatory=$true)][string]$PythonPath)
$ErrorActionPreference = 'Stop'
$envPath = Join-Path $PSScriptRoot 'runtime\model-env'
& $PythonPath -m venv $envPath
if ($LASTEXITCODE -ne 0) { throw 'Python 3.12 x64 is required.' }
& (Join-Path $envPath 'Scripts\python.exe') -m pip install --disable-pip-version-check -r (Join-Path $PSScriptRoot 'model\requirements.txt')
if ($LASTEXITCODE -ne 0) { throw 'Optional model runtime installation failed.' }
Write-Output 'Optional model runtime ready. No NPU driver or system power setting was changed.'
