[CmdletBinding(DefaultParameterSetName = 'Full')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Full')][string]$LabRoot,
    [Parameter(Mandatory, ParameterSetName = 'OtaSetup')][switch]$OtaSetupOnly,
    [ValidatePattern('^2\.\d+\.\d+$')][string]$Version = '2.0.1',
    [Parameter(Mandatory)][string]$FrontendRoot,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$lab = if (!$OtaSetupOnly) { (Resolve-Path -LiteralPath $LabRoot).Path }
$frontend = (Resolve-Path -LiteralPath $FrontendRoot).Path
foreach ($file in 'ArtemisFrontend.exe','runtime\scrcpy.exe','runtime\scrcpy-server','assets\scrcpy.png') {
    if (!(Test-Path -LiteralPath (Join-Path $frontend $file) -PathType Leaf)) { throw "Missing frontend component: $file" }
}
$output = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$name = if ($OtaSetupOnly) { 'ArtemisOS-2.0-Preview-OTA-Setup.zip' } else { "ArtemisOS-$Version-Preview-Windows-x64.zip" }
$archivePath = Join-Path $output $name
$pendingPath = $archivePath + '.part'
if ([IO.File]::Exists($archivePath) -or [IO.File]::Exists($pendingPath)) { throw 'The preview archive already exists.' }
$launcher = Join-Path $output 'ArtemisPreviewProcess.dll'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& rtk proxy $compiler /nologo /target:library /platform:x64 /optimize+ ('/out:' + $launcher) (Join-Path $project 'desktop\frontend\PreviewProcess.cs')
if ($LASTEXITCODE -ne 0) { throw 'Failed to build the Windows preview process launcher.' }

$inputs = if (!$OtaSetupOnly) { @(
    @{name='preview.zip'; destination='preview'; directory='emulator'; sha1='228dd0ad251c78ebb058d17df274aa63ba9d32c3'},
    @{name='api37-google-apis.zip'; destination='sdk/system-images/android-37.0/google_apis'; directory='x86_64'; sha1='a266cfbcf4d6c769b166c0af4d68eff0e4f4a5e3'}
) }
$payload = @(foreach ($item in $inputs) {
    $file = Join-Path $lab $item.name
    $sha1 = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA1)
    $sha256 = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    $stream = [IO.FileStream]::new($file, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read, 1048576, [IO.FileOptions]::SequentialScan)
    try {
        $buffer = [byte[]]::new(1048576)
        while (($count = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $sha1.AppendData($buffer, 0, $count)
            $sha256.AppendData($buffer, 0, $count)
        }
        $official = [BitConverter]::ToString($sha1.GetHashAndReset()).Replace('-', '').ToLowerInvariant()
        $hash = [BitConverter]::ToString($sha256.GetHashAndReset()).Replace('-', '').ToLowerInvariant()
    } finally {
        $stream.Dispose()
        $sha1.Dispose()
        $sha256.Dispose()
    }
    if ($official -cne $item.sha1) {
        throw "Official SDK archive checksum mismatch: $($item.name)"
    }
    @{file=('payload/' + $item.name); destination=$item.destination; directory=$item.directory; sha256=$hash}
})

$zip = [IO.Compression.ZipFile]::Open($pendingPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $payload) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $lab (Split-Path -Leaf $entry.file)), $entry.file, [IO.Compression.CompressionLevel]::NoCompression)
    }
    foreach ($name in 'Install-Preview.ps1','Start-ArtemisOS20.ps1','Start-Preview.cmd','Start-Preview.vbs',
        'Configure-Preview.cmd','Configure-Preview.ps1','Preview-Settings.ps1','Preview-Graphics.ps1','Preview-Guest.ps1','Offline-Preview-README.txt') {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PSScriptRoot $name), $name)
    }
    foreach ($name in 'settings.ps1','ArtemisOS15.ico') {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $project ('stage/' + $name)), $name)
    }
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $launcher, 'ArtemisPreviewProcess.dll')
    foreach ($file in Get-ChildItem -LiteralPath $frontend -File -Recurse | Where-Object Extension -ne '.pdb') {
        $relative = $file.FullName.Substring($frontend.Length + 1).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, ('update/frontend/' + $relative))
    }
    $updateRoot = Join-Path $project 'stage\update'
    foreach ($name in 'core.ps1','apply.ps1','recovery.ps1','windows-update.ps1','Check-Update.cmd','trusted-key.xml') {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $updateRoot $name), ('update/' + $name))
    }
    $stableBase = [uri][IO.File]::ReadAllText((Join-Path $updateRoot 'server.txt')).Trim()
    if ($stableBase.Scheme -cne 'https' -or !$stableBase.AbsolutePath.EndsWith('/ota/')) { throw 'Invalid stable OTA base for preview packaging.' }
    $entries = [ordered]@{'version.ini'="[ArtemisOS-20-Preview]`r`nVersion=$Version`r`n"; 'update/server.txt'=$stableBase.AbsoluteUri}
    if (!$OtaSetupOnly) {
        foreach ($name in 'adb.exe','AdbWinApi.dll','AdbWinUsbApi.dll','source.properties') {
            $relative = 'sdk/platform-tools/' + $name
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $lab $relative), $relative)
        }
        foreach ($name in 'Android-SDK-License.txt','Android-Emulator-Preview-License.txt') {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $project ('stage/licenses/' + $name)), ('licenses/' + $name))
        }
        $entries['payload.json'] = ConvertTo-Json -InputObject $payload -Depth 4
    }
    foreach ($entry in $entries.GetEnumerator()) {
        $writer = [IO.StreamWriter]::new($zip.CreateEntry($entry.Key).Open(), [Text.UTF8Encoding]::new($false))
        try { $writer.Write([string]$entry.Value) } finally { $writer.Dispose() }
    }
} finally { $zip.Dispose() }

[IO.File]::Move($pendingPath, $archivePath)
$hash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText(($archivePath + '.sha256'), ($hash + ' *' + [IO.Path]::GetFileName($archivePath) + [Environment]::NewLine), [Text.Encoding]::ASCII)
Get-Item -LiteralPath $archivePath
