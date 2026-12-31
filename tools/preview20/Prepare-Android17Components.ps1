# Build-only. BaseApp is a clean application stage (no SDK or AVD required).
# PayloadRoot is an offline staging tree containing the original standalone
# preview/emulator, licenses, and system image. Never point it at a live install.
param(
    [Parameter(Mandatory)][string]$Archives,
    [Parameter(Mandatory)][string]$BaseApp,
    [Parameter(Mandatory)][string]$PayloadRoot,
    [Parameter(Mandatory)][string]$AppRoot,
    [switch]$VerifyPayload
)
$ErrorActionPreference='Stop'
$archivesDir=(Resolve-Path -LiteralPath $Archives).Path
$payload=(Resolve-Path -LiteralPath $PayloadRoot).Path
if(Test-Path -LiteralPath $AppRoot){ throw 'Use a new application stage.' }
if(!$VerifyPayload -and ((Test-Path "$payload\preview\engine") -or (Test-Path "$payload\sdk\platform-tools") -or (Test-Path "$payload\ArtemisOS.exe"))){throw 'Expected a clean payload stage.'}
$inputs=@{
    'emulator_windows_x64-17269585.zip'='eea72e491c8e08a777d2820ea5bccc968bd00a77d12db080c87c73f67c15fbdb'
    'platform-tools_r37.0.3-win.zip'='89d108360a3bf2924d3bea837239edaccc22fd6ff5befd3787c4348a9fe4f09d'
    'scrcpy-win64-v5.2.zip'='f5f70ed1f7fa09577f1b6d79743623bfd52f325c5e4d3c37eec6771d8234e0fa'
    'upstream-sdl.sh'='ee5dea61c4373bbbf2eb017c35ca0405a3d0b6102e9c79e7dc864e198e6a57b9'
}
function Get-ComponentHash([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant() }
foreach($key in $inputs.Keys) {
    if((Get-ComponentHash (Join-Path $archivesDir $key)) -ne $inputs[$key]){throw "Unexpected dependency: $key"}
}
$app=[IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AppRoot)).FullName
Copy-Item -LiteralPath (Join-Path $BaseApp 'update') -Destination "$app\update" -Recurse
$frontend="$app\update\frontend"
$notices="$frontend\third-party"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$expected=@{}
foreach($key in $inputs.Keys | Where-Object {$_ -like '*.zip'}) {
    $archive=[IO.Compression.ZipFile]::OpenRead((Join-Path $archivesDir $key))
    try {
        foreach($entry in $archive.Entries) {
            if(!$entry.Name){continue}
            $name=$entry.FullName.Replace('\','/')
            if($name -eq 'scrcpy-win64-v5.2/SDL3.dll'){
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,"$frontend\runtime\SDL3.dll",$true)
                continue
            }
            if($name -match '^emulator/(.+)$'){ $file=Join-Path "$payload\preview\engine" $Matches[1] }
            elseif ($name -match '^platform-tools/(source\.properties|NOTICE\.txt|adb\.exe|AdbWinApi\.dll|AdbWinUsbApi\.dll)$'){
                $file=Join-Path "$payload\sdk" $name
            } else {continue}
            $expected[$file]=$true
            if(!$VerifyPayload){
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$file,$false)
            }
            $stream=$entry.Open()
            try{$hash=Get-FileHash -InputStream $stream -Algorithm SHA256}finally{$stream.Dispose()}
            if((Get-ComponentHash $file) -ne $hash.Hash){throw "Component mismatch: $name"}
        }
    } finally {$archive.Dispose()}
}
foreach($file in Get-ChildItem "$payload\preview\engine","$payload\sdk\platform-tools" -Recurse -File) {
    if(!$expected.ContainsKey($file.FullName)){throw "Unexpected runtime file: $($file.Name)"}
}
if($expected.Count -lt 10){throw 'Missing SDK archive contents'}
$enc=[Text.UTF8Encoding]::new($false)
$manifest=Get-Content "$notices\sources.json" -Raw|ConvertFrom-Json
if($manifest.scrcpyVersion -ne '4.1'){throw 'Requires the paired ArtemisOS 4.1 display client and server.'}
$manifest.runtimeProvenance='ArtemisOS 17 uses the scrcpy 4.1 client and its paired custom Android service. Only SDL3.dll is from the official v5.2 win64 release. The original 4.1 source archive inventory describes the base distribution.'
$manifest|Add-Member -NotePropertyName sdlArchive -NotePropertyValue @{url='https://github.com/Genymobile/scrcpy/releases/download/v5.2/scrcpy-win64-v5.2.zip';sha256=$inputs['scrcpy-win64-v5.2.zip']}
$sdl=$manifest.dependencies|Where-Object name -eq SDL
$sdl.version='3.4.22'
$sdl.source='https://github.com/libsdl-org/SDL/archive/refs/tags/release-3.4.22.tar.gz'
Copy-Item -LiteralPath "$archivesDir\upstream-sdl.sh" -Destination "$notices\upstream-sdl.sh" -Force
$notice=[IO.File]::ReadAllText("$notices\NOTICE.txt").Replace('SDL 3.4.12','SDL 3.4.22')
[IO.File]::WriteAllText("$notices\NOTICE.txt",$notice,$enc)
foreach($record in $manifest.files | Where-Object file -in 'NOTICE.txt','upstream-sdl.sh'){
    $path=Join-Path $notices $record.file
    $record.size=(Get-Item $path).Length
    $record.sha256=Get-ComponentHash $path
}
foreach($record in $manifest.binaryFiles | Where-Object file -in 'SDL3.dll','scrcpy-server'){
    $record.sha256=Get-ComponentHash (Join-Path "$frontend\runtime" $record.file)
}
[IO.File]::WriteAllText("$notices\sources.json",($manifest|ConvertTo-Json -Depth 16),$enc)
[IO.File]::WriteAllLines("$app\version.ini",@('[ArtemisOS-20-Preview]','Version=2.3.3'),[Text.Encoding]::ASCII)
& "$PSScriptRoot\..\Build-Frontend.ps1" -Android17 -OutputDirectory "$app\compiled"
Copy-Item "$app\compiled\ArtemisFrontend.exe" "$app\ArtemisOS.exe"
"Verified $($expected.Count) SDK files. Application staged at $app."
