[CmdletBinding()]
param([string]$InstallRoot, [switch]$CheckOnly, [switch]$Install)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1') -ErrorAction Stop
if (!$InstallRoot) { $InstallRoot = (Read-Host 'Enter the ArtemisOS 15 installation folder').Trim().Trim('"') }
if ($InstallRoot -notmatch '^[A-Za-z]:[\\/]') { throw 'Use the full Windows installation folder path.' }
$root = [IO.Path]::GetFullPath($InstallRoot)
$update = Join-Path $root 'update'
foreach ($file in @('version.ini','sdk/emulator/emulator.exe','update/core.ps1','update/apply.ps1','update/trusted-key.xml')) {
    if (![IO.File]::Exists((Join-Path $root $file))) { throw 'The specified folder is not a complete ArtemisOS 15 installation.' }
}
if ([IO.File]::ReadAllLines((Join-Path $root 'version.ini')) -cnotcontains '[ArtemisOS]') {
    throw 'This recovery tool is for ArtemisOS 15.'
}
. (Join-Path $update 'core.ps1')
Assert-UpdatePathSafe $update
$version = Get-UpdateVersion $root
if ($version -notin @('1.1.1','1.2.0')) { throw 'Use this recovery tool with ArtemisOS 15 version 1.1.1 or 1.2.0.' }
$offer = Get-UpdateOffer $root
if (!$offer) { Write-Output "ArtemisOS $version is up to date."; return }
Write-Output "ArtemisOS $version -> $($offer.Manifest.to)"
Write-Output $offer.Manifest.notes
if ($CheckOnly) { return }
if (!$Install -and (Read-Host 'Close this emulator and save your work. Download and install now? [y/N]') -ine 'y') { return }

$sdk = (Join-Path $root 'sdk\emulator').TrimEnd('\') + '\'
function Assert-EmulatorClosed {
    $instances = Get-CimInstance Win32_Process -Filter "Name='qemu-system-x86_64.exe' OR Name='qemu-system-x86_64-headless.exe' OR Name='emulator.exe'"
    foreach ($instance in $instances) {
        if (!$instance.ExecutablePath -or $instance.ExecutablePath.StartsWith($sdk, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Close the emulator before installing the update.'
        }
    }
}
$mutex = [Threading.Mutex]::new($false, (Get-UpdateMutexName $root))
$lockHeld = $false
try {
    try { $lockHeld = $mutex.WaitOne(30000) } catch [Threading.AbandonedMutexException] { $lockHeld = $true }
    if (!$lockHeld) { throw 'Another update is running.' }
    Assert-EmulatorClosed
    $staged = Stage-UpdateOffer $root $offer
    Assert-EmulatorClosed
    $global:LASTEXITCODE = 0
    & (Join-Path $update 'apply.ps1') -Staging $staged -Serial 'emulator-5554' -NoRestart
    if ($LASTEXITCODE -ne 0 -or (Get-UpdateVersion $root) -cne $offer.Manifest.to) {
        throw 'Update did not complete. Check data\update\update.log.'
    }
    Write-Output "ArtemisOS $($offer.Manifest.to) installed. Run this tool again if you upgraded from 1.1.1."
} finally {
    if ($lockHeld) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
