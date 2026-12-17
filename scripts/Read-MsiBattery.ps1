param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\artifacts\msi-raw-read.json'),
    [ValidateRange(1,25)][int]$Samples = 3,
    [ValidateRange(5,60)][int]$IntervalSeconds = 15
)
$ErrorActionPreference = 'Stop'
# Read-only diagnostic for the exact DSDT reviewed on this machine.
# Only MSI method 9, selectors 2 and 3. No setters, drivers, or settings changes.
$rows = @()
$result = [ordered]@{ StartedUtc=[DateTime]::UtcNow.ToString('O'); Method='MSI_ACPI.Get_MasterBattery'; Rows=@(); Error=$null }
try {
    $identity=Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
    if($identity.SystemManufacturer -ne 'Micro-Star International Co., Ltd.' -or
       $identity.SystemProductName -ne 'Raider 16 Max HX B2WJ' -or
       $identity.BIOSVersion -ne 'E2651IMS.113') { throw 'Machine/BIOS does not match the audited read-only register map.' }
    $instances=@(Get-CimInstance -Namespace root\wmi -ClassName MSI_ACPI | Where-Object Active)
    if($instances.Count -ne 1) { throw 'Expected exactly one active MSI ACPI instance.' }
    $instance=$instances[0]
    function Read-BatteryBlock([ValidateSet(2,3)][byte]$Selector) {
        $bytes=New-Object byte[] 32
        $bytes[0]=$Selector
        $package=New-CimInstance -Namespace root\wmi -ClassName Package_32 -ClientOnly -Property @{Bytes=$bytes}
        $answer=Invoke-CimMethod -InputObject $instance -MethodName Get_MasterBattery -Arguments @{Data=$package}
        [byte[]]$data=$answer.Data.Bytes
        if($data.Length -ne 32 -or $data[0] -ne 1) { throw 'Invalid MSI battery response length/status.' }
        return ,$data
    }
    for($i=0;$i -lt $Samples;$i++) {
        if($i -gt 0) { Start-Sleep -Seconds $IntervalSeconds }
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $current=Read-BatteryBlock 2
        $voltage=Read-BatteryBlock 3
        $repeat=Read-BatteryBlock 2
        $watch.Stop()
        $u=[int]$current[7]+256*[int]$current[8]
        $u2=[int]$repeat[7]+256*[int]$repeat[8]
        $mv=[int]$voltage[3]+256*[int]$voltage[4]
        $signed=if($u -ge 32768) { $u-65536 } else { $u }
        $signed2=if($u2 -ge 32768) { $u2-65536 } else { $u2 }
        $native=Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus | Where-Object Active | Select-Object -First 1
        $watts=-$signed*$mv/1000000.0
        $valid=($u -ne 65535 -and $u2 -ne 65535 -and $signed -lt 0 -and $signed2 -lt 0 -and
            [Math]::Abs($signed-$signed2) -le 500 -and $mv -ge 8000 -and $mv -le 25000 -and
            [Math]::Abs($mv-[int]$native.Voltage) -le 500 -and $watts -gt 0.1 -and $watts -lt 300 -and
            $native.Discharging -and -not $native.PowerOnline -and -not $native.Charging)
        $rows += [ordered]@{ TimestampUtc=[DateTime]::UtcNow.ToString('O'); QueryMs=$watch.Elapsed.TotalMilliseconds;
            CurrentBlockHex=[BitConverter]::ToString($current); VoltageBlockHex=[BitConverter]::ToString($voltage);
            CurrentRawHex=('0x{0:X4}' -f $u); Current_mA=$signed; RepeatedCurrent_mA=$signed2; Voltage_mV=$mv;
            EcRemaining_mAh=([int]$voltage[1]+256*[int]$voltage[2]);
            EcFull_mAh=([int]$current[5]+256*[int]$current[6]);
            NativeRemaining_mWh=$native.RemainingCapacity; NativeVoltage_mV=$native.Voltage; NativeRate_mW=$native.DischargeRate;
            NativeDischarging=$native.Discharging; NativePowerOnline=$native.PowerOnline;
            Validated=$valid; DischargeWatts=$(if($valid){$watts}else{$null}) }
    }
} catch { $result.Error=$_.Exception.Message }
$result.Rows=@($rows)
$result.CompletedUtc=[DateTime]::UtcNow.ToString('O')
$target=[IO.Path]::GetFullPath($OutputPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
$result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $target -Encoding UTF8
if($result.Error) { exit 1 }
