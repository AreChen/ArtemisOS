[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Install)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1') -ErrorAction Stop
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'core.ps1')
$product = if ([IO.File]::ReadAllLines((Join-Path $root 'version.ini')) -ccontains '[ArtemisOS-20-Preview]') {
    'ArtemisOS-20-Preview'
} else { 'ArtemisOS-15' }

if ($product -eq 'ArtemisOS-20-Preview') {
    $pending = Join-Path $root 'data\update\pending\applying.flag'
    Assert-UpdatePathSafe $pending
    if (Test-Path -LiteralPath $pending -PathType Leaf) {
        $recovery = Join-Path $PSScriptRoot 'frontend\ota-recovery.ps1'
        Assert-UpdatePathSafe $recovery
        if ((Test-Path -LiteralPath "$PSScriptRoot\frontend\workspace-update.ps1") -or !(Test-Path -LiteralPath $recovery -PathType Leaf)) {
            $recovery = Join-Path $PSScriptRoot 'recovery.ps1'
        }
        Assert-UpdatePathSafe $recovery
        if ($CheckOnly) { throw '上次更新未完成。请关闭 ArtemisOS，再运行更新以恢复。' }
        & $recovery -Preview
    }
}

$offer = Get-UpdateOffer $root $product
if ($null -eq $offer) {
    Write-Output "ArtemisOS $(Get-UpdateVersion $root) is up to date."
    return
}
Write-Output "ArtemisOS $($offer.Manifest.from) -> $($offer.Manifest.to)"
Write-Output $offer.Manifest.notes
if ($CheckOnly) { return }
if (!$Install -and (Read-Host 'Close this emulator and save your work. Download and install now? [y/N]') -ine 'y') { return }

$mutex = [Threading.Mutex]::new($false, (Get-UpdateMutexName $root))
$lockHeld = $false
try {
    try { $lockHeld = $mutex.WaitOne(30000) } catch [Threading.AbandonedMutexException] { $lockHeld = $true }
    if (!$lockHeld) { throw 'Another update is running.' }
    $staged = Stage-UpdateOffer $root $offer $product
    $global:LASTEXITCODE = 0
    & (Join-Path $PSScriptRoot 'apply.ps1') -Staging $staged -Serial 'emulator-5554' -Product $product -RequireClosed -NoRestart
    if ($LASTEXITCODE -ne 0 -or (Get-UpdateVersion $root) -cne $offer.Manifest.to) {
        throw 'Update did not complete. Close the emulator and check data\update\update.log.'
    }
    Write-Output "ArtemisOS $($offer.Manifest.to) installed. Start the emulator when ready."
} finally {
    if ($lockHeld) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
