[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppRoot,
    [string]$PayloadRoot = '',
    [string]$OutputDirectory = '',
    [string]$Compiler = (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    [string]$GalleryApk = (Join-Path $PSScriptRoot '..\..\stage\update\frontend\guest\Gallery.apk'),
    [ValidatePattern('^r(?:[2-9]|[1-9][0-9]+)$')][string]$InstallerRevision,
    [switch]$FastStart,
    [switch]$GpuiWizard,
    [string]$PackedSource,
    [ValidatePattern('^Artemis2Test-[a-zA-Z0-9-]{4,42}$')][string]$FixtureId
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if (!$PayloadRoot) {
    $PayloadRoot = Join-Path $project 'build\release-2.0-preview\features-201\publish\exact fresh smoke'
}
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $project 'dist'
}
$app = (Resolve-Path -LiteralPath $AppRoot).Path
$payload = (Resolve-Path -LiteralPath $PayloadRoot).Path
$compilerPath = (Resolve-Path -LiteralPath $Compiler).Path
if (!(Test-Path -LiteralPath $GalleryApk -PathType Leaf)) { throw 'Build the gallery APK with tools\Build-GalleryApp.ps1 before packaging.' }
$gallery = (Resolve-Path -LiteralPath $GalleryApk).Path

foreach ($file in 'ArtemisOS.exe', 'version.ini', 'update\frontend\runtime\scrcpy.exe',
        'update\frontend\runtime\scrcpy-server', 'update\frontend\assets\scrcpy.png',
        'update\core.ps1', 'update\apply.ps1', 'update\recovery.ps1', 'update\windows-update.ps1',
        'update\Check-Update.cmd', 'update\trusted-key.xml', 'update\server.txt') {
    if (![IO.File]::Exists((Join-Path $app $file))) { throw "Missing ArtemisOS application file: $file" }
}
$metadata = [IO.File]::ReadAllText((Join-Path $app 'version.ini'))
$versionLine = [regex]::Match($metadata, '(?m)^\[ArtemisOS-20-Preview\]\r?\nVersion=(2\.\d+\.\d+)\r?$')
if (!$versionLine.Success) { throw 'The application version.ini must contain the ArtemisOS 2 preview product and version.' }
$version = $versionLine.Groups[1].Value
$guestUpdate = @()
if ([version]$version -ge [version]'2.2.0') {
    foreach ($file in 'update\bridge.ps1', 'update\ArtemisUpdate.apk') {
        if (![IO.File]::Exists((Join-Path $app $file))) { throw "Missing Android update component: $file" }
    }
    $guestUpdate = @('/DGuestUpdate')
}

$image = Join-Path $payload 'sdk\system-images\android-37.0\google_apis\x86_64'
if ([version]$version -ge [version]'2.4.0' -and !(Test-Path -LiteralPath "$app\update\frontend\workspace-update.ps1" -PathType Leaf)) {
    throw 'Missing workspace OTA component.'
}
if ($version -eq '2.3.4' -or $version -like '2.4.*' -or $version -like '2.5.*') {
    $metadata52 = Get-Content -LiteralPath "$app\update\frontend\third-party\sources.json" -Raw | ConvertFrom-Json
    if ($metadata52.scrcpyVersion -ne '5.2' -or $metadata52.androidImage.archiveSha256 -ne '75ed072b88f9bb7edde0e3d22427deddbdad8be168b058a79269b55de40f6f25') {
        throw 'Expected the pinned scrcpy 5.2 and Android 17 R08 staging manifest.'
    }
    $runtime = "$app\update\frontend\runtime"
    foreach ($name in 'scrcpy.exe','scrcpy-server','avcodec-63.dll','avformat-63.dll','avutil-61.dll','swresample-7.dll','SDL3.dll','libusb-1.0.dll') {
        $records = @($metadata52.binaryFiles | Where-Object file -eq $name)
        if ($records.Count -ne 1 -or (Get-FileHash -LiteralPath "$runtime\$name").Hash -ne $records[0].sha256) {
            throw "Mismatched scrcpy 5.2 runtime: $name"
        }
    }
    $service = $metadata52.androidService
    $serverDigest = '738703755e3c82c463ee68640d68eb51ca74bd69b4b943cd7e87d504923d626a'
    if ($service.protocolVersion -ne '5.2' -or $service.revision -ne 'artemis-display-17-r3' -or
        $service.upstreamArchiveSha256 -ne 'c920f5d70b2eec242cf8f227e68ad01a8e75e2e7328ee579940d937986f2ff34' -or
        $service.serverSha256 -ne $serverDigest -or
        (Get-FileHash -LiteralPath "$runtime\scrcpy-server").Hash -ne $serverDigest -or
        (Get-FileHash -LiteralPath "$runtime\scrcpy.exe").Hash -ne 'ab93971344fe2a46b50fd8417337abe10c86e1fd1d8f9f585a7edc9ef7b36c56') {
        throw 'Expected the matching scrcpy 5.2 Windows client and pinned ArtemisOS 17 test console.'
    }
    # R08 is published with Pkg.Revision=7. Check content, never rewrite its revision.
    $pinned = @{
        'kernel-ranchu'='B044F78DB74915D62F87D70824538E6061C923883C808AF88B905AF41CEE12BE'
        'ramdisk.img'='6CF2A1E65C1FEBBDA9E627997F73E89481D085456FE2090DAF4A1C826C742E0B'
        'vendor.img'='FA67565513EBB5C935A513EDD3CD254E36E619473C563CFFE3CFAB017513DB49'
        'system.img'='1803FE79A90A9D5E070FF203581E1001770D71EE82FFAF1A26277480DE7188C8'
        'encryptionkey.img'='522BD0B6A2C92E37DE465059BB9487BB9597A9AAE032B469A8EBE0B38146D8C3'
    }
    foreach ($item in $pinned.GetEnumerator()) {
        if ((Get-FileHash -LiteralPath (Join-Path $image $item.Key)).Hash -ne $item.Value) {
            throw "Unexpected Android image component: $($item.Key)"
        }
    }
}
foreach ($file in 'kernel-ranchu', 'ramdisk.img', 'source.properties', 'system.img', 'vendor.img') {
    if (![IO.File]::Exists((Join-Path $image $file))) { throw "Missing Android 17 Google APIs image file: $file" }
}
foreach ($file in 'preview\emulator\emulator.exe',
        'preview\emulator\source.properties', 'sdk\platform-tools\adb.exe',
        'sdk\platform-tools\AdbWinApi.dll', 'sdk\platform-tools\AdbWinUsbApi.dll',
        'licenses\Android-SDK-License.txt', 'licenses\Android-Emulator-Preview-License.txt') {
    if (![IO.File]::Exists((Join-Path $payload $file))) { throw "Missing Android SDK payload file: $file" }
}
$runtimeProperties = [IO.File]::ReadAllLines((Join-Path $payload 'preview\emulator\source.properties'))
$classic = $runtimeProperties -contains 'Pkg.Path=emulator' -and
    $runtimeProperties -contains 'Pkg.Revision=37.3.10' -and $runtimeProperties -contains 'Pkg.BuildId=16970787'
if ($classic) {
    $engineFiles = @('qemu\windows-x86_64\qemu-system-x86_64.exe',
        'qemu\windows-x86_64\qemu-system-x86_64-headless.exe', 'modern-vulkan.json')
} elseif ($runtimeProperties -contains 'Pkg.Path=emulators;16969890' -and $runtimeProperties -contains 'Pkg.Revision=37.1.10') {
    $engineFiles = @('bin\qemu-system-x86_64.exe')
} else { throw 'Unsupported Android 17 runtime package/version.' }
foreach ($file in $engineFiles) {
    if (![IO.File]::Exists((Join-Path $payload ('preview\emulator\' + $file)))) { throw "Missing runtime component: $file" }
}

$output = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
$revisionFlag = @()
if ($GpuiWizard) {
    if (!$FastStart -or $InstallerRevision -or [version]$version -lt [version]'2.5.0') { throw 'The GPUI install UI requires a FastStart 2.5+ payload with the matching product version.' }
    $revisionFlag += '/DGpuiWizard'
}
if ($FixtureId) {
    $revisionFlag += @('/DPreviewFixture',"/DPreviewAppId=$FixtureId","/DPreviewName=$FixtureId","/DPreviewDefaultDir=$FixtureId")
}
if ([IO.Directory]::Exists((Join-Path $payload 'preview\engine'))) {
    $properties = [IO.File]::ReadAllLines((Join-Path $payload 'preview\engine\source.properties'))
    if ($classic -or $properties -notcontains 'Pkg.Path=emulators;17269585' -or $properties -notcontains 'Pkg.Revision=37.1.12') {
        throw 'Unsupported pairing of embedded and standalone runtimes.'
    }
    foreach ($file in 'emulator.exe','bin\qemu-system-x86_64.exe','lib\qemu\gfxstream_backend.dll','lib\qemu\goldfish.dll','lib64\libvulkan_lvp.dll') {
        if (![IO.File]::Exists((Join-Path $payload "preview\engine\$file"))) { throw "Missing embedded component: $file" }
    }
    $revisionFlag += '/DEmbeddedEngine'
} elseif ([version]$version -ge [version]'2.3.3') { throw 'Missing Android 17 embedded runtime.' }
$name = "ArtemisOS-Offline-Installer-$version.exe"
if ($InstallerRevision) {
    $revisionFlag += "/DInstallerRevision=$InstallerRevision"
    $name = "ArtemisOS-Offline-Installer-$version-$InstallerRevision.exe"
}
$baseName = [IO.Path]::GetFileNameWithoutExtension($name)
$destination = $output
if ($FastStart) {
    $revisionFlag += '/DFastStart'
    $destination = Join-Path $output "$baseName-FastStart"
    if (Test-Path -LiteralPath $destination) { throw "Output already exists: $destination" }
}
$artifact = Join-Path $destination $name
$checksum = $artifact + '.sha256'
if ([IO.File]::Exists($artifact) -or [IO.File]::Exists($checksum)) {
    throw "An installer or checksum already exists for $version in $output."
}

$work = [IO.Directory]::CreateDirectory((Join-Path $output ('.preview-installer-' + [guid]::NewGuid().ToString('N')))).FullName
$pending = Join-Path $work $name
$pendingChecksum = if ($FastStart) { Join-Path $work 'SHA256SUMS.txt' } else { $pending + '.sha256' }
$files = @($name)
if ($FastStart) { $files += "$baseName-1.bin" }
try {
    if ($GpuiWizard) {
        if (!$FastStart -or $app -ne $payload) {throw 'GPUI requires FastStart and a unified stage'}
        $removal = "$work-removal.iss"
        # ISCC removes matching -1.bin files when clearing old disk slices.
        $revisionFlag += @(& "$PSScriptRoot\New-IndexedPayload.ps1" -AppRoot $app -Archive "$work.apf" -RemovalList $removal -PackedSource $PackedSource)
    }
    & rtk proxy $compilerPath /Q ('/DAppRoot=' + $app) ('/DPayloadRoot=' + $payload) ('/DGalleryApk=' + $gallery) @guestUpdate @revisionFlag ('/O' + $work) (Join-Path $project 'installer-preview.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE." }
    if ($GpuiWizard) { [IO.File]::Move("$work.apf","$work\$baseName-1.bin") }
    if ([IO.Directory]::GetFileSystemEntries($work).Length -ne $files.Count) {
        throw "Unexpected number of Inno Setup output files in $work"
    }
    $sums = foreach ($fileName in $files) {
        $path = Join-Path $work $fileName
        if ((Get-Item -LiteralPath $path).Length -le 0) { throw "Empty installer component: $fileName" }
        $stream = [IO.FileStream]::new($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read, 4MB, [IO.FileOptions]::SequentialScan)
        $sha256 = [Security.Cryptography.SHA256]::Create()
        try {
            $hash = [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '').ToLowerInvariant()
            "$hash *$fileName"
        } finally {
            $stream.Dispose()
            $sha256.Dispose()
        }
    }
    [IO.File]::WriteAllLines($pendingChecksum, [string[]]@($sums), [Text.Encoding]::ASCII)
    if ($FastStart) {
        # Publish both parts and their hashes together or leave the destination untouched.
        [IO.Directory]::Move($work, $destination)
        Get-ChildItem -LiteralPath $destination -File
    } else {
        [IO.File]::Move($pending, $artifact)
        [IO.File]::Move($pendingChecksum, $checksum)
        Get-Item -LiteralPath $artifact
    }
} finally {
    if ($GpuiWizard -and $removal) { [IO.File]::Delete($removal) }
    if ($GpuiWizard) { [IO.File]::Delete("$work.apf") }
    if ([IO.Directory]::Exists($work)) {
        foreach ($fileName in $files) { [IO.File]::Delete((Join-Path $work $fileName)) }
        [IO.File]::Delete($pendingChecksum)
        if (![IO.Directory]::GetFileSystemEntries($work).Length) { [IO.Directory]::Delete($work, $false) }
        else { Write-Warning "Unexpected compiler artifacts were left for inspection in $work" }
    }
}
