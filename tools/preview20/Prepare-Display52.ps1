# Android 17 local release. Does not alter the shared Android 15 display staging.
param(
    [Parameter(Mandatory)][string]$Archives,
    [Parameter(Mandatory)][string]$BaseApp,
    [Parameter(Mandatory)][string]$AppRoot
)
$ErrorActionPreference='Stop'
$archivesDir=(Resolve-Path -LiteralPath $Archives).Path
$base=(Resolve-Path -LiteralPath $BaseApp).Path
if(Test-Path -LiteralPath $AppRoot){throw 'Use an empty new application staging path.'}
$zip="$archivesDir\scrcpy-win64-v5.2.zip"
$digest='f5f70ed1f7fa09577f1b6d79743623bfd52f325c5e4d3c37eec6771d8234e0fa'
function Get-DisplayDigest([string]$path) {(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
if((Get-DisplayDigest $zip) -ne $digest){throw 'Unexpected scrcpy release archive.'}
if((Get-Content "$base\version.ini") -notcontains 'Version=2.3.3'){throw 'Expected a clean 2.3.3 base application.'}
$app=[IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AppRoot)).FullName
$front="$app\update\frontend"
$runtime=[IO.Directory]::CreateDirectory("$front\runtime").FullName
$notices=[IO.Directory]::CreateDirectory("$front\third-party").FullName
Get-ChildItem "$base\update" -File |Copy-Item -Destination "$app\update"
foreach($name in 'assets','guest'){Copy-Item -LiteralPath "$base\update\frontend\$name" -Destination $front -Recurse}
$names=@('scrcpy.exe','SDL3.dll','avcodec-63.dll','avformat-63.dll','avutil-61.dll','swresample-7.dll','libusb-1.0.dll','LICENSE.txt')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$source=[IO.Compression.ZipFile]::OpenRead($zip)
try{
    $records=foreach($name in $names){
        $entry=$source.GetEntry("scrcpy-win64-v5.2/$name")
        if(!$entry){throw "Missing release file: $name"}
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,"$runtime\$name",$false)
        [ordered]@{file=$name;size=$entry.Length;sha256=Get-DisplayDigest "$runtime\$name"}
    }
}finally{$source.Dispose()}
$serverBuild="$app\display-build"
& "$PSScriptRoot\..\Build-SecureDisplayServer.ps1" -Android17SourceArchive "$archivesDir\scrcpy-5.2.tar.gz" -OutputDirectory $serverBuild
$server=Get-Content "$serverBuild\manifest.json" -Raw |ConvertFrom-Json
Copy-Item "$serverBuild\scrcpy-server" "$runtime\scrcpy-server"
$records += [ordered]@{file='scrcpy-server';size=(Get-Item "$runtime\scrcpy-server").Length;sha256=Get-DisplayDigest "$runtime\scrcpy-server"}
$old="$base\update\frontend\third-party"
Get-ChildItem -LiteralPath $old -File |Where-Object Name -Match '^(dav1d|FFmpeg|GCC|libusb|MinGW|SDL|zlib)-' |Copy-Item -Destination $notices
Copy-Item -LiteralPath "$runtime\LICENSE.txt" -Destination "$notices\scrcpy-LICENSE.txt"
$assets=[ordered]@{
    'scrcpy-5.2.tar.gz'='c920f5d70b2eec242cf8f227e68ad01a8e75e2e7328ee579940d937986f2ff34'
    'ffmpeg-9.1.tar.xz'='1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433'
    'dav1d-1.5.5.tar.xz'='ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e'
    'SDL-release-3.4.22.tar.gz'='57f2e10625fcc9190e3393d1c28dc9162e86c72414c50fff679d3e3c3519c349'
    'libusb-1.0.30.tar.gz'='2ae28adb0bb9558c86135c4e1c11b320b0805461e207a64a6e520a114094bf07'
}
$src=[IO.Directory]::CreateDirectory("$app\display-sources").FullName
foreach($name in $assets.Keys){
    $file=Join-Path $archivesDir $name
    if($name -eq 'libusb-1.0.30.tar.gz'){$file="$PSScriptRoot\..\..\third-party\scrcpy-4.1\source-archives\$name"}
    if((Get-DisplayDigest $file) -ne $assets[$name]){throw "Unexpected source: $name"}
    Copy-Item -LiteralPath $file -Destination $src
}
& rtk proxy tar -xf "$src\scrcpy-5.2.tar.gz" -C $src scrcpy-5.2/app/deps
if($LASTEXITCODE){throw 'Cannot extract upstream recipes.'}
foreach($name in 'dav1d','ffmpeg','libusb','sdl'){
    Copy-Item "$src\scrcpy-5.2\app\deps\$name.sh" "$notices\upstream-$name.sh"
}
$manifest=[ordered]@{
    scrcpyVersion='5.2';platform='windows-x86_64';officialArchiveSha256=$digest
    releaseUrl='https://github.com/Genymobile/scrcpy/releases/tag/v5.2'
    runtimeProvenance='Official Windows client and FFmpeg 9.1 DLLs. Android 17 test console service built from matching 5.2 sources with ArtemisOS modifications.'
    androidService=$server
    redistributionReviewStatus='local-validation-only'
    binaryFiles=$records;sourceArchives=$assets
    androidImage=[ordered]@{archive='x86_64-37.0_r08.zip';sourcePropertiesRevision=7;archiveSha256='75ed072b88f9bb7edde0e3d22427deddbdad8be168b058a79269b55de40f6f25'}
}
$manifest|ConvertTo-Json -Depth 6|Set-Content -LiteralPath "$notices\sources.json" -Encoding UTF8
@'
ArtemisOS 17 2.3.4 local validation build
scrcpy 5.2 Windows client and Android server, Genymobile and contributors, Apache 2.0.
Android service modified by ArtemisOS for the local Android 17 test console.
Protected test windows can appear on the Windows desktop. Use synthetic data only.
SDL 3.4.22 (zlib), FFmpeg 9.1 (LGPL), dav1d 1.5.5 (BSD), libusb 1.0.30 (LGPL).
See accompanying notices, sources.json and the upstream build recipes. The
display-sources directory is kept separately with the local build.
DLLs may be replaced with compatible versions. Reverse engineering to debug
modifications of the LGPL libraries is permitted.
'@|Set-Content "$notices\NOTICE.txt" -Encoding UTF8
[IO.File]::WriteAllLines("$app\version.ini",@('[ArtemisOS-20-Preview]','Version=2.3.4'),[Text.Encoding]::ASCII)
& "$PSScriptRoot\..\Build-Frontend.ps1" -Android17 -OutputDirectory "$app\compiled"
Copy-Item "$app\compiled\ArtemisFrontend.exe" "$app\ArtemisOS.exe"
Copy-Item "$app\ArtemisOS.exe" "$front\ArtemisFrontend.exe"
