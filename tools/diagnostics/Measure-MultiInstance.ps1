param([Parameter(Mandatory)][string]$Root,[ValidateRange(5,600)][int]$Seconds=30,[string]$OutputPath)
$ErrorActionPreference = 'Stop'
$prefix = (Resolve-Path -LiteralPath $Root).Path.TrimEnd('\') + '\'
function Get-InstanceProcesses {
    Get-Process -Name 'qemu-system-x86_64','emulator','ArtemisOS','ArtemisOS.Multi','scrcpy','netsimd' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { [pscustomobject]@{ Id=$_.Id; Name=$_.ProcessName; Cpu=$_.CPU; Start=$_.StartTime.Ticks; WorkingSet=$_.WorkingSet64; Commit=$_.PrivateMemorySize64 } }
}
$begin = @(Get-InstanceProcesses)
$clock = [Diagnostics.Stopwatch]::StartNew()
$free = @()
do {
    $free += (Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB
    Start-Sleep -Seconds 2
} while ($clock.Elapsed.TotalSeconds -lt $Seconds)
$end = @(Get-InstanceProcesses)
$elapsed = $clock.Elapsed.TotalSeconds
$memory = Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "Name like 'qemu%' OR Name like 'ArtemisOS%' OR Name like 'emulator%' OR Name like 'scrcpy%' OR Name like 'netsimd%'"
$rows = foreach ($p in $end) {
    $prev = $begin | Where-Object { $_.Id -eq $p.Id -and $_.Start -eq $p.Start }
    $private = ($memory | Where-Object IDProcess -eq $p.Id).WorkingSetPrivate
    [pscustomobject]@{ pid=$p.Id; name=$p.Name; cpuPct=if($prev){ [Math]::Round(($p.Cpu-$prev.Cpu)*100/($elapsed*[Environment]::ProcessorCount),3) };
        privateMiB=[Math]::Round($private/1MB); workingMiB=[Math]::Round($p.WorkingSet/1MB); commitMiB=[Math]::Round($p.Commit/1MB) }
}
$result=[pscustomobject]@{
    seconds=[Math]::Round($elapsed,1)
    stable=(@(Compare-Object $begin $end -Property Id,Start).Count -eq 0)
    vms=@($rows | Where-Object name -eq 'qemu-system-x86_64').Count
    viewers=@($rows | Where-Object name -eq 'scrcpy').Count
    meanProcessCpuPct=[Math]::Round(($rows | Measure-Object cpuPct -Sum).Sum,2)
    privateGiB=[Math]::Round(($rows | Measure-Object privateMiB -Sum).Sum/1024,2)
    commitGiB=[Math]::Round(($rows | Measure-Object commitMiB -Sum).Sum/1024,2)
    minSystemAvailableGiB=[Math]::Round(($free | Measure-Object -Minimum).Minimum,2)
    processes=$rows
}
if ($OutputPath) { $result | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 -LiteralPath $OutputPath }
$result
