param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$install = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$install) { throw 'Install Visual Studio Build Tools with Desktop development with C++.' }
$vc = (Get-ChildItem -Directory "$install\VC\Tools\MSVC" | Sort-Object Name -Descending | Where-Object { Test-Path "$_\bin\Hostx64\x64\cl.exe" } | Select-Object -First 1).FullName
$kits = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$sdk = (Get-ChildItem -Directory "$kits\Include" | Sort-Object Name -Descending | Where-Object { Test-Path "$kits\bin\$($_.Name)\x64\fxc.exe" } | Select-Object -First 1).Name
if (!$sdk) { throw 'Install the Windows 10/11 SDK with fxc.' }
$inc = "$kits\Include\$sdk"
$lib = "$kits\Lib\$sdk"
$obj = Join-Path $PSScriptRoot '..\obj\Orbit'
New-Item -ItemType Directory -Force -Path $obj,$OutputDirectory | Out-Null
foreach($entry in 'VS','PS') {
    & "$kits\bin\$sdk\x64\fxc.exe" /nologo /O3 /T "$($entry.ToLowerInvariant())_5_0" /E $entry /Fh "$obj\$entry.h" /Vn "g$entry" "$PSScriptRoot\Orbit.hlsl"
    if ($LASTEXITCODE) { throw "Shader compile failed for $entry." }
}
$includes = @($obj,"$vc\include","$inc\um","$inc\shared","$inc\ucrt","$inc\winrt") | ForEach-Object { "/I$_" }
$libs = @("$vc\lib\x64","$lib\um\x64","$lib\ucrt\x64") | ForEach-Object { "/LIBPATH:$_" }
& "$vc\bin\Hostx64\x64\cl.exe" /nologo /std:c++17 /W4 /EHsc /O2 /MT /utf-8 /LD $includes "/Fo$obj\Orbit.obj" "/Fe$OutputDirectory\DerrickOrbit.dll" "$PSScriptRoot\Orbit.cpp" /link $libs "/IMPLIB:$obj\DerrickOrbit.lib" d3d11.lib dxgi.lib dxguid.lib
if ($LASTEXITCODE) { throw 'Failed to build the P16 viewer.' }
