[CmdletBinding()]
param(
    [ValidateSet('default', 'google_apis')][string]$Image = 'google_apis',
    [ValidateSet('auto','hardware','software','host','swiftshader','swangle','vulkan','vulkan_intel','vulkan_amd','lavapipe')][string]$Graphics = 'auto',
    [ValidateSet(5584)][int]$Port = 5584,
    [switch]$Headless,
    [switch]$ExternalDisplay,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$SessionId,
    [int]$FrontendPid,
    [long]$FrontendStartTimeUtcTicks
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$updateCore = Join-Path $root 'update\core.ps1'
$mutex = $null
$lockHeld = $false
$sessionPath = $null
$vm = $null
function Set-PreviewSession([string]$State, [string]$Renderer = '', [string]$Failure = '') {
    if (!$sessionPath) { return }
    $record = @{
        schemaVersion = 1; sessionId = $SessionId; installRoot = $root; serial = "emulator-$Port"
        frontendPid = $FrontendPid; frontendStartTimeUtcTicks = $FrontendStartTimeUtcTicks; state = $State
        emulatorPid = 0; emulatorStartTimeUtcTicks = 0; actualRenderer = $Renderer; error = $Failure
    }
    if ($vm) { $record.emulatorPid = $vm.Id; $record.emulatorStartTimeUtcTicks = $vmTicks }
    $pending = $sessionPath + '.tmp'
    [IO.File]::WriteAllText($pending, (ConvertTo-Json $record -Compress), [Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($sessionPath)) { [IO.File]::Replace($pending, $sessionPath, [NullString]::Value) }
    else { [IO.File]::Move($pending, $sessionPath) }
}

function Test-PreviewBoot {
    # ADB may print an offline error while Android is starting.
    $ErrorActionPreference = 'Continue'
    $result = & $adb -P $adbPort -s $transport shell getprop sys.boot_completed 2>$null
    if ($LASTEXITCODE -ne 0) {
        & $adb -P $adbPort connect $transport 2>$null | Out-Null
        return $false
    }
    return $result -eq '1'
}

function Stop-PreviewAttempt {
    if (!$vm -or $vm.HasExited) { return }
    $enginePath = Join-Path $emulatorRoot 'bin\qemu-system-x86_64.exe'
    $identity = 'avdstart,serial_number=' + $Port + ',adb_port=' + ($Port + 1) + ','
    foreach ($child in Get-CimInstance Win32_Process -Filter ("ParentProcessId=" + $vm.Id)) {
        if ($child.ExecutablePath -ne $enginePath -or !$child.CommandLine.Contains($identity)) { continue }
        $owned = Get-Process -Id $child.ProcessId -ErrorAction SilentlyContinue
        if ($owned -and $owned.Path -ieq $enginePath -and $owned.StartTime -ge $vm.StartTime) {
            $owned.Kill()
            [void]$owned.WaitForExit(5000)
        }
    }
    if (!$vm.WaitForExit(2000)) { $vm.Kill(); [void]$vm.WaitForExit(3000) }
}

if ($ExternalDisplay) {
    if ($Headless -or !$SessionId -or $FrontendPid -le 0 -or $FrontendStartTimeUtcTicks -le 0) {
        throw 'Invalid custom frontend session.'
    }
    $frontend = Get-Process -Id $FrontendPid
    $expected = Join-Path $root 'update\frontend\ArtemisFrontend.exe'
    if ($frontend.Path -ine $expected -or $frontend.StartTime.ToUniversalTime().Ticks -ne $FrontendStartTimeUtcTicks) {
        throw 'Custom frontend process identity has changed.'
    }
    $runtime = [IO.Directory]::CreateDirectory((Join-Path $root 'data\runtime')).FullName
    $sessionPath = Join-Path $runtime "$SessionId.json"
}
try {
if (Test-Path -LiteralPath $updateCore -PathType Leaf) {
    . $updateCore
    $mutex = [Threading.Mutex]::new($false, (Get-UpdateMutexName $root))
    try { $lockHeld = $mutex.WaitOne(30000) } catch [Threading.AbandonedMutexException] { $lockHeld = $true }
    if (!$lockHeld) { throw 'Wait for the ArtemisOS update to finish before starting the preview.' }
    & (Join-Path $root 'update\recovery.ps1') -Preview
}
$sdk = Join-Path $root 'sdk'
$emulatorRoot = Join-Path $root 'preview\emulator'
$emulator = Join-Path $emulatorRoot 'emulator.exe'
$adb = Join-Path $sdk 'platform-tools\adb.exe'
. (Join-Path $root 'Preview-Settings.ps1')
. (Join-Path $root 'Preview-Guest.ps1')
Add-Type -Path (Join-Path $root 'ArtemisPreviewProcess.dll')
$preferences = Get-ArtemisPreviewPreferences $root
$resources = Get-ArtemisPreviewResources $preferences.Profile
$display = Get-ArtemisPreviewDisplay $preferences.Resolution
$resolved = if ($Graphics -eq 'auto') { Resolve-ArtemisPreviewGraphics -Preference $preferences.Graphics }
    else { Resolve-ArtemisPreviewGraphics -Preference $Graphics }
if ($preferences.GraphicsWarning -and $Graphics -eq 'auto') { Write-Warning $preferences.GraphicsWarning }
if ($resolved.Warning) { Write-Warning $resolved.Warning }
$sourceProperties = Get-Content -LiteralPath (Join-Path $emulatorRoot 'source.properties')
if ('Pkg.Path=emulators;16969890' -cnotin $sourceProperties -or
    'Pkg.Revision=37.1.10' -cnotin $sourceProperties) {
    throw 'This preview requires the verified Windows Emulator (Preview) build 16969890.'
}
$imagePath = Join-Path $sdk "system-images\android-37.0\$Image\x86_64"
foreach ($file in @($adb, $emulator, (Join-Path $emulatorRoot 'bin\qemu-system-x86_64.exe')) +
    @('kernel-ranchu', 'ramdisk.img', 'source.properties', 'system.img', 'vendor.img' |
      ForEach-Object { Join-Path $imagePath $_ })) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing preview input: $file" }
}

$adbPort = 5043
$transport = "127.0.0.1:$($port + 1)"
$activePorts = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port
if ($port -in $activePorts -or ($port + 1) -in $activePorts) {
    throw "The preview AVD ports $port and $($port + 1) are already in use."
}
$env:ANDROID_SDK_ROOT = $sdk
$env:ANDROID_HOME = $sdk
$env:ANDROID_AVD_HOME = [IO.Directory]::CreateDirectory((Join-Path $root 'avd')).FullName
$env:ANDROID_USER_HOME = [IO.Directory]::CreateDirectory((Join-Path $root 'android-user')).FullName
$env:ANDROID_EMULATOR_HOME = $env:ANDROID_USER_HOME
$env:ANDROID_ADB_SERVER_PORT = [string]$adbPort
$env:ADB_SERVER_SOCKET = "tcp:127.0.0.1:$adbPort"
$env:TEMP = [IO.Directory]::CreateDirectory((Join-Path $root 'temp')).FullName
$env:TMP = $env:TEMP
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'

$name = if ($Image -eq 'default') { 'ArtemisOS_20_Lab' } else { 'ArtemisOS_20_GoogleApis_Lab' }
$avd = [IO.Directory]::CreateDirectory((Join-Path $env:ANDROID_AVD_HOME "$name.avd")).FullName
[IO.File]::WriteAllLines((Join-Path $env:ANDROID_AVD_HOME "$name.ini"), @(
    'avd.ini.encoding=UTF-8', "path=$avd", 'target=android-37.0'
))
$config = Join-Path $avd 'config.ini'
if (!(Test-Path -LiteralPath $config)) {
    @"
AvdId=$name
PlayStore.enabled=false
abi.type=x86_64
avd.ini.displayname=ArtemisOS 2.0 Preview
avd.ini.encoding=UTF-8
disk.dataPartition.size=8G
fastboot.forceColdBoot=yes
hw.audioInput=no
hw.camera.back=none
hw.camera.front=none
hw.cpu.arch=x86_64
hw.cpu.ncore=4
hw.device.manufacturer=Google
hw.device.name=pixel_8
hw.gpu.enabled=yes
hw.gpu.mode=auto
hw.keyboard=yes
hw.lcd.density=320
hw.lcd.height=1600
hw.lcd.width=720
hw.mainKeys=no
hw.ramSize=4096
hw.sdCard=yes
image.sysdir.1=system-images/android-37.0/$Image/x86_64/
runtime.network.latency=none
runtime.network.speed=full
showDeviceFrame=no
sdcard.size=1024M
skin.dynamic=yes
skin.name=720x1600
tag.id=$Image
target=android-37.0
vm.heapSize=256
"@ | Set-Content -LiteralPath $config -Encoding ASCII
}

$settings = [ordered]@{
    'hw.cpu.ncore' = $resources.Cpu; 'hw.ramSize' = $resources.MemoryMB
    'hw.lcd.width' = $display.Width; 'hw.lcd.height' = $display.Height; 'hw.lcd.density' = $display.Density
    'skin.name' = "$($display.Width)x$($display.Height)"; 'hw.sdCard' = 'yes'
    'hw.lcd.vsync' = 60
}
$configLines = [Collections.Generic.List[string]]::new()
foreach ($line in [IO.File]::ReadAllLines($config)) {
    if (($line -split '=', 2)[0].Trim() -notin $settings.Keys) { $configLines.Add($line) }
}
if (!($configLines -match '^sdcard\.size\s*=')) { $configLines.Add('sdcard.size=1024M') }
foreach ($entry in $settings.GetEnumerator()) { $configLines.Add("$($entry.Key)=$($entry.Value)") }
[IO.File]::WriteAllLines($config, $configLines, [Text.UTF8Encoding]::new($false))
$carrierProfile = Initialize-ArtemisPreviewCarrier $imagePath $preferences.Carrier
$data = [IO.Directory]::CreateDirectory((Join-Path $root 'data')).FullName
$localeMarker = Join-Path $avd '.artemis-locale-initialized'

& $adb -P $adbPort start-server
if ($LASTEXITCODE -ne 0) { throw 'Failed to start the preview ADB server.' }
& $adb -P $adbPort disconnect $transport | Out-Null
$device = if ($Graphics -eq 'auto') { $preferences.GraphicsDevice } else { '' }
$candidates = @(Get-ArtemisPreviewGraphicsCandidates -Graphics $resolved.Key -GraphicsDevice $device)
$logs = [IO.Directory]::CreateDirectory((Join-Path $root 'logs')).FullName
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
foreach ($candidate in $candidates) {
    $gpuMode = $candidate.GpuMode
    $emulatorArguments = @('-avd', $name, '-gpu', $gpuMode, '-port', $port, '-no-boot-anim', '-no-snapshot', '-no-metrics',
        '-timezone', 'Asia/Shanghai', '-icc-profile', ('"' + $carrierProfile + '"'), '-verbose')
    if ($preferences.VideoCompat -eq '1') { $emulatorArguments += @('-feature', '-HardwareDecoder') }
    if ($Headless) { $emulatorArguments += @('-no-window', '-no-audio') }
    if ($ExternalDisplay) { $emulatorArguments += '-no-window' }
    $stdout = Join-Path $logs "$stamp-$gpuMode.stdout.log"
    $stderr = Join-Path $logs "$stamp-$gpuMode.stderr.log"
    $previous = @{}
    try {
        foreach ($key in $candidate.Environment.Keys) {
            $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
            [Environment]::SetEnvironmentVariable($key, $candidate.Environment[$key], 'Process')
        }
        $vm = [ArtemisOS.Preview.NativeProcess]::Start($emulator, ($emulatorArguments -join ' '), $emulatorRoot, $stdout, $stderr)
        $vmTicks = $vm.StartTime.ToUniversalTime().Ticks
    } finally {
        foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
    }
    Set-PreviewSession 'starting'
    $selected = $null
    $engineReady = $false
    $graphicsFailure = $null
    $graphicsDeadline = [DateTime]::UtcNow.AddMinutes(3)
    $until = [DateTime]::UtcNow.AddMinutes(12)
    do {
        if ($vm.HasExited) { break }
        if (!$engineReady) {
            try {
                if (!$selected) { $selected = Get-ArtemisPreviewActiveGraphics -Candidate $candidate -LogPaths @($stdout, $stderr) }
                $engineReady = $selected -and (Select-String -LiteralPath $stdout, $stderr -Pattern 'Gfxstream initialized successfully' -Quiet)
            } catch { $graphicsFailure = $_.Exception.Message; break }
            if (!$engineReady -and [DateTime]::UtcNow -ge $graphicsDeadline) {
                $graphicsFailure = 'Renderer initialization timed out.'; break
            }
        }
        if ($engineReady) {
            if (Test-PreviewBoot) {
                if (![IO.File]::Exists($localeMarker)) {
                    Initialize-ArtemisPreviewLocale $adb $transport
                    [IO.File]::WriteAllText($localeMarker, '1')
                }
                Initialize-ArtemisPreviewApps $adb $transport $data $preferences.Cleanup
                $adapter = $selected.Line.Trim() -replace '^.*Graphics Adapter\s+', ''
                Set-PreviewSession 'ready' "$($candidate.Text) · $adapter"
                Write-Output "ArtemisOS ready: $($candidate.Text) / $adapter. ADB: $adbPort / $transport. Logs: $logs"
                return
            }
        }
        Start-Sleep -Milliseconds 1000
    } while ([DateTime]::UtcNow -lt $until)
    if ($graphicsFailure) {
        Stop-PreviewAttempt
        if ($resolved.Key -ne 'auto' -or $gpuMode -ne 'host') { throw "$graphicsFailure Logs: $logs" }
        Write-Warning "$graphicsFailure Trying Lavapipe."
    }
    if (!$vm.HasExited) { throw "Android startup timed out. Diagnostic logs: $logs" }
    $activePorts = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port
    if ($port -in $activePorts -or ($port + 1) -in $activePorts) {
        throw "The preview engine is still holding its ports after the launcher exited. Diagnostic logs: $logs"
    }
    if (!$graphicsFailure -and $gpuMode -eq 'host' -and $resolved.Key -eq 'auto') {
        Write-Warning "Hardware startup exited with code $($vm.ExitCode). Trying Lavapipe."
    }
}
throw "Could not start the Windows QEMU preview. Diagnostic logs: $logs"
} catch {
    if ($vm -and !$vm.HasExited -and !$engineReady) {
        try { Stop-PreviewAttempt } catch { Write-Warning $_.Exception.Message }
    }
    Set-PreviewSession 'failed' '' $_.Exception.Message
    throw
} finally {
    if ($lockHeld) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
}
