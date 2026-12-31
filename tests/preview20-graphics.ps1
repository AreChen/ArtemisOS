$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'stage\settings.ps1')
. (Join-Path $root 'tools\preview20\Preview-Graphics.ps1')

function Assert-Equal($Actual, $Expected, [string]$Context) {
    if ($Actual -cne $Expected) { throw "$Context expected '$Expected', got '$Actual'." }
}

function Assert-Throws([scriptblock]$Action, [string]$Context) {
    try { $null = & $Action } catch { return }
    throw "$Context should have thrown."
}

$modes = @(Get-ArtemisPreviewGraphicsOptions)
Assert-Equal ($modes.Key -join ',') 'auto,vulkan,vulkan_intel,vulkan_amd,lavapipe' 'Available modes'
Assert-Equal ((Get-ArtemisPreviewGraphicsCandidates auto).GpuMode -join ',') 'host,lavapipe' 'Automatic fallback'
foreach ($preference in @('host', 'hardware')) {
    Assert-Equal (Resolve-ArtemisPreviewGraphics $preference).Key 'vulkan' $preference
}
foreach ($preference in @('software', 'swiftshader', 'swangle')) {
    Assert-Equal (Resolve-ArtemisPreviewGraphics $preference).Key 'lavapipe' $preference
}
foreach ($preference in @('host', 'swiftshader', 'swangle')) {
    Assert-Equal ([bool](Resolve-ArtemisPreviewGraphics $preference).Warning) $true "$preference compatibility notice"
}

$intel = [pscustomobject]@{
    Name = 'Intel(R) UHD Graphics 770'; PNPDeviceID = 'PCI\VEN_8086&DEV_A780\1'; ConfigManagerErrorCode = 0
}
$amd = [pscustomobject]@{
    Name = 'AMD Radeon RX 7900 XTX'; PNPDeviceID = 'PCI\VEN_1002&DEV_744C\2'; ConfigManagerErrorCode = 0
}
$controllers = @($intel, $amd)
$intelCandidate = Get-ArtemisPreviewGraphicsCandidates vulkan_intel -VideoControllers $controllers
$amdCandidate = Get-ArtemisPreviewGraphicsCandidates vulkan_amd -GraphicsDevice $amd.PNPDeviceID -VideoControllers $controllers
Assert-Equal $intelCandidate.Environment['ANDROID_EMU_VK_SELECT_GPU'] $intel.Name 'Intel renderer override'
Assert-Equal $amdCandidate.Environment['ANDROID_EMU_VK_SELECT_GPU'] $amd.Name 'AMD renderer override'
Assert-Throws { Get-ArtemisPreviewGraphicsCandidates vulkan_amd -GraphicsDevice $intel.PNPDeviceID -VideoControllers $controllers } 'Wrong vendor instance ID'
Assert-Throws { Get-ArtemisPreviewGraphicsCandidates swiftshader } 'Unverified GPU mode launch'

$logPath = [IO.Path]::GetTempFileName()
try {
    $date = '10:53:50.829102 74720 INFO    frame_buffer.cpp:1580 | '
    Set-Content -LiteralPath $logPath -Value @(
        "${date}Graphics Adapter Vendor Intel Corporation (Vendor 0x8086)"
        "${date}Graphics Adapter $($intel.Name)"
    )
    Assert-Equal (Get-ArtemisPreviewActiveGraphics $intelCandidate $logPath) $null 'Adapter reported without graphics API'
    Add-Content -LiteralPath $logPath -Value "${date}Graphics API Version Vulkan 1.4.344"
    $selected = Get-ArtemisPreviewActiveGraphics $intelCandidate $logPath
    Assert-Equal $selected.Line "${date}Graphics Adapter $($intel.Name)" 'Verified Intel Vulkan'
    Assert-Throws { Get-ArtemisPreviewActiveGraphics $amdCandidate $logPath } 'Wrong active adapter'

    $softwareCandidate = Get-ArtemisPreviewGraphicsCandidates lavapipe
    Assert-Throws { Get-ArtemisPreviewActiveGraphics $softwareCandidate $logPath } 'Wrong active software renderer'
    Set-Content -LiteralPath $logPath -Value @(
        "${date}Graphics Adapter Vendor Mesa (Vendor 0x10005)"
        "${date}Graphics Adapter llvmpipe (LLVM 21.1.8, 256 bits)"
        "${date}Graphics API Version Vulkan 1.4.368"
    )
    $selected = Get-ArtemisPreviewActiveGraphics $softwareCandidate $logPath
    Assert-Equal $selected.Line "${date}Graphics Adapter llvmpipe (LLVM 21.1.8, 256 bits)" 'Verified Lavapipe'
    $hardwareCandidate = Get-ArtemisPreviewGraphicsCandidates vulkan
    Assert-Equal $hardwareCandidate.Environment['ANDROID_EMU_VK_SELECT_GPU'] $null 'Generic GPU selection'
    Assert-Throws { Get-ArtemisPreviewActiveGraphics $hardwareCandidate $logPath } 'Software fallback while selecting hardware'
} finally {
    Remove-Item -LiteralPath $logPath
}

Write-Output 'Preview GPU preference, fallback, adapter selection and renderer validation checks passed.'
