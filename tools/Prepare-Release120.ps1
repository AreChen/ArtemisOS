param(
    [Parameter(Mandatory = $true)][string]$Archive,
    [switch]$Compile
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
foreach ($module in @('Microsoft.PowerShell.Utility', 'Microsoft.PowerShell.Management')) {
    Import-Module (Join-Path $PSHOME ('Modules\' + $module + '\' + $module + '.psd1')) -ErrorAction Stop
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$project = Split-Path -Parent $PSScriptRoot
$previous = Join-Path $project 'releases\1.1.1'
$sourceStage = Join-Path $project 'stage'
$release = Join-Path $project 'build\release-1.2.0\candidate'
$package = Join-Path $release 'package'
$stage = Join-Path $package 'stage'
$sdk = Join-Path $stage 'sdk'
$previousSdk = Join-Path $previous 'sdk'
$archivePath = (Resolve-Path -LiteralPath $Archive).ProviderPath
$archiveSha1 = '7599293267e61ce67423f87848ff8219da09258b'
$systemImage = 'system-images\android-35\google_apis\x86_64\system.img'
$changedProductFiles = @('configure.ps1', 'launch.ps1', 'settings.ps1', 'version.ini')

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Copy-ReleaseFile([string]$Source, [string]$Destination) {
    $item = Get-Item -LiteralPath $Source -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Expected an ordinary release input: $Source" }
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Destination))
    [IO.File]::Copy($item.FullName, $Destination, $false)
}

if (Test-Path -LiteralPath $release) { throw 'Refusing to overwrite a frozen release candidate.' }
if (([IO.File]::ReadAllLines((Join-Path $sourceStage 'version.ini')) -cnotcontains 'Version=1.2.0') -or
    ([IO.File]::ReadAllLines((Join-Path $previous 'version.ini')) -cnotcontains 'Version=1.1.1')) {
    throw 'Expected source version 1.2.0 and frozen baseline 1.1.1.'
}
if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA1).Hash.ToLowerInvariant() -cne $archiveSha1) {
    throw 'The Windows x64 Emulator 37.3.10 archive checksum does not match the Google SDK index.'
}
$originalImage = Join-Path $previousSdk $systemImage
$imageHash = Get-Sha256 $originalImage
if ($imageHash -cne 'ab633cc0504a61c6006cd39d2b371dff8e341f0176e70384597692d7d90a2752') {
    throw 'The baseline Android 15 image is not the released image.'
}

$official = Join-Path $release 'official'
$adapted = Join-Path $release 'adapted-emulator'
[void][IO.Directory]::CreateDirectory($release)
[IO.Compression.ZipFile]::ExtractToDirectory($archivePath, $official)
& (Join-Path $PSScriptRoot 'Prepare-ModernVulkanRuntime.ps1') -SourceEmulator (Join-Path $official 'emulator') -Output $adapted
& (Join-Path $PSScriptRoot 'Prepare-SlimSdk.ps1') -SourceSdk $previousSdk -SystemImage $originalImage -EmulatorDirectory $adapted -Output $sdk

$baselineRuntime = Join-Path $previousSdk 'emulator'
$targetRuntime = Join-Path $sdk 'emulator'
$changedRuntimeFiles = @(foreach ($file in Get-ChildItem -LiteralPath $baselineRuntime -File -Recurse) {
    $relative = $file.FullName.Substring($baselineRuntime.Length + 1)
    $target = Join-Path $targetRuntime $relative
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "OTA cannot remove a baseline runtime file: $relative" }
    if ((Get-Sha256 $file.FullName) -cne (Get-Sha256 $target)) { $relative }
})
$addedRuntimeFiles = @(foreach ($file in Get-ChildItem -LiteralPath $targetRuntime -File -Recurse) {
    $relative = $file.FullName.Substring($targetRuntime.Length + 1)
    if (-not (Test-Path -LiteralPath (Join-Path $baselineRuntime $relative) -PathType Leaf)) { $relative }
})

foreach ($file in Get-ChildItem -LiteralPath $previous -File) {
    $source = if ($file.Name -cin $changedProductFiles) { Join-Path $sourceStage $file.Name } else { $file.FullName }
    Copy-ReleaseFile $source (Join-Path $stage $file.Name)
}
foreach ($name in @('licenses', 'update')) {
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $previous $name) -File -Recurse -Force) {
        Copy-ReleaseFile $file.FullName (Join-Path $stage $file.FullName.Substring($previous.Length + 1))
    }
}
foreach ($name in @('ArtemisOS15-wizard.png', 'ArtemisOS15-banner.bmp', 'carrier-operators.xml')) {
    Copy-ReleaseFile (Join-Path $sourceStage $name) (Join-Path $stage $name)
}
foreach ($name in @('installer.iss', 'ChineseSimplified.isl', 'tools\InstallerUpgrade.iss',
        'tools\InstallerOtaConfig.iss', 'tools\Optimize-SparseFreshInstall.ps1')) {
    Copy-ReleaseFile (Join-Path $project $name) (Join-Path $package $name)
}
$carrierPath = 'system-images\android-35\google_apis\x86_64\data\misc\modem_simulator\etc\modem_simulator\files\numeric_operator.xml'
if ((Get-Sha256 (Join-Path $stage 'carrier-operators.xml')) -cne (Get-Sha256 (Join-Path $previousSdk $carrierPath))) {
    throw 'The installer carrier overlay differs from the released Android image payload.'
}
$manifest = Join-Path $package 'tools\installer-payload.ini'
& (Join-Path $PSScriptRoot 'Write-InstallerPayloadManifest.ps1') -PackageRoot $package -SdkRoot $sdk -OutputFile $manifest
$record = [ordered]@{
    version = '1.2.0'
    from = '1.1.1'
    package = $package
    runtimeVersion = '37.3.10'
    runtimeBuild = '16970787'
    runtimeChannel = 'stable'
    archiveSha1 = $archiveSha1
    archiveSha256 = Get-Sha256 $archivePath
    systemImageSha256 = $imageHash
    changedProductFiles = $changedProductFiles
    changedRuntimeFiles = $changedRuntimeFiles
    addedRuntimeFiles = $addedRuntimeFiles
    installerManifestSha256 = Get-Sha256 $manifest
    userDataIncluded = $false
}
[IO.File]::WriteAllText((Join-Path $release 'inputs.json'), ($record | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
if ($Compile) {
    $compiler = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
    & rtk proxy $compiler /Qp ('/DSdkSource=' + $sdk) ('/DPayloadManifest=' + $manifest) ('/DSparseImageSha256=' + $imageHash) ('/O' + $release) (Join-Path $package 'installer.iss')
    if ($LASTEXITCODE) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE." }
}
