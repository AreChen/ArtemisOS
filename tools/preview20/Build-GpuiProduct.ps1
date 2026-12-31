# Build the desktop and headless engine as a versioned pair. All work stays
# in a clean local app stage; never sync an installed copy or reuse a user AVD.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppRoot,
    [string]$OutputDirectory,
    [string]$PackedSource,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..").Path
$app=(Resolve-Path -LiteralPath $AppRoot).Path
. "$root\stage\update\core.ps1"
Assert-UpdatePathSafe $app
if (!$app.StartsWith("$root\build\",[StringComparison]::OrdinalIgnoreCase) -or
    (Split-Path $app -Leaf) -ne 'app'){throw 'Specify a clean build stage named app, never the installed copy.'}
$release=Split-Path -LiteralPath $app
$version=Get-UpdateVersion $app
if([version]$version -lt [version]'2.5.0'){throw 'Expected GPUI 2.5+ stage'}
if (!$OutputDirectory){$OutputDirectory="$root\dist\workspace17-$version"}
$output=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory).TrimEnd('\')
if(!$output.StartsWith("$root\dist\",[StringComparison]::OrdinalIgnoreCase) -and
   !$output.StartsWith("$root\build\",[StringComparison]::OrdinalIgnoreCase)){throw 'Specify a local build or dist output.'}
Assert-UpdatePathSafe $output
if (Test-Path -LiteralPath $output){throw "Output already exists: $output"}
$new=[IO.Directory]::CreateDirectory("$release\pack-$([guid]::NewGuid().ToString('N'))").FullName
foreach($item in Get-ChildItem -LiteralPath $app -Force){
    if ($item.Name -notin 'version.ini','update','licenses','sdk','preview','ArtemisOS.exe'){throw "Unexpected stage item: $($item.Name)"}
}
function Get-ArtifactHash([string]$FilePath) {
    $stream=[IO.FileStream]::new($FilePath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read,4MB,[IO.FileOptions]::SequentialScan)
    $sha=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant()}finally{$stream.Dispose();$sha.Dispose()}
}
function Read-StageRecords {
    foreach ($file in Get-ChildItem -LiteralPath $app -Recurse -File -Force|Sort-Object FullName){
        $path=$file.FullName.Substring($app.Length+1).Replace('\','/')
        if ($path -match '(^|/)(?:instances|avd|logs|userdata-qemu.*|\.secrets|data/update)(?:/|$)' -or
            $path -match '\.(?:dpapi|pfx|clixml|pdb|dmp|log|key|qcow2)$' -or
            ($path -match '\.pem$' -and $path -ne 'preview/emulator/fishtank/lib/ca-bundle.pem') -or $file.Name -eq '.artemis-preview-payload'){
            throw "Non-distribution path $path"
        }
        Assert-UpdatePathSafe $file.FullName
        $fixed=($path -in 'update/trusted-key.xml','update/server.txt','update/recovery.ps1' -or
            $path -match '^(?:licenses/|sdk/platform-tools/|sdk/system-images/.+/(?:data/|encryptionkey\.img))')
        if(!$fixed){[void](Get-UpdateTarget $app $path 'ArtemisOS-20-Preview')}
        [pscustomobject]@{Path=$path;SHA256=(Get-ArtifactHash $file.FullName);Size=$file.Length;OtaEligible=(!$fixed)}
    }
}
Write-Host "Building ArtemisOS 17 $version using the pinned Rust toolchain"
if (!$PackedSource) { & "$PSScriptRoot\Sync-WorkspaceRelease.ps1" -AppRoot $app -Offline:$Offline }
$notices="$app\update\frontend\third-party\ArtemisOS-Rust-NOTICES.txt"
Assert-UpdatePathSafe $notices
& "$PSScriptRoot\Write-DesktopNotices.ps1" -Destination $notices
$records=@(Read-StageRecords)
$baseline="$new\baseline-$version.csv"
$records|Export-Csv -LiteralPath $baseline -Encoding UTF8 -NoTypeInformation
$stem="ArtemisOS-Offline-Installer-$version"
& "$PSScriptRoot\Build-PreviewInstaller.ps1" -AppRoot $app -PayloadRoot $app -OutputDirectory "$new\engine" -FastStart -GpuiWizard -GalleryApk "$app\update\frontend\guest\Gallery.apk" -PackedSource $PackedSource
$engine="$new\engine\$stem-FastStart"
$artifact="ArtemisOS-17-$version-Offline"
$bundle="$new\$artifact"
$payload="$bundle\payload"
[void][IO.Directory]::CreateDirectory($payload)
foreach ($name in "$stem.exe","$stem-1.bin") {
    $file=Join-Path $engine $name
    $hash=Get-ArtifactHash $file
    if ([IO.File]::ReadAllLines("$engine\SHA256SUMS.txt") -cnotcontains "$hash *$name"){throw "Engine changed after packaging: $name"}
    [IO.File]::Copy($file,"$payload\$name")
}
$launcher="ArtemisOS-Setup-$version.exe"
& "$PSScriptRoot\Build-GpuiUi.ps1" -Destination "$bundle\$launcher" -Payload $payload -Offline:$Offline
[void][IO.Directory]::CreateDirectory("$bundle\licenses")
foreach ($name in 'LICENSE','NOTICE') {
    [IO.File]::Copy("$root\$name", "$bundle\licenses\ArtemisOS-$name.txt")
}
& "$PSScriptRoot\Write-DesktopNotices.ps1" -Installer -Destination "$bundle\licenses\Installer-Rust-NOTICES.txt"
foreach ($license in @(Get-ChildItem "$app\licenses" -File)+@(Get-Item -LiteralPath $notices)){
    [IO.File]::Copy($license.FullName,"$bundle\licenses\$($license.Name)")
}
$hint=@"
ArtemisOS 17   /   v$version    ·    Windows x64

请先完整解压这个目录，双击 $launcher。
保留同目录的 payload 文件夹，不要单独移动安装程序。

更新前请在工作台停止全部实例，再关闭工作台和单机窗口。
识别到已有 ArtemisOS 17 时，会沿用原安装目录并保留各实例的数据。
安装过程中无需运行脚本、手工解压镜像或安装 Android Studio。

单机启动使用桌面上的 ArtemisOS 2，多开请使用 ArtemisOS 17 多开工作台。
点设备名称查看和修改设置，点启动按钮开机。关闭工作台会停止工作台实例，最小化可保持运行。独立窗口需单独关闭。
卸载时选择 Windows 设置中的“已安装的应用”，保留实例数据。
如果重新安装，选择原目录即可继续使用。

本地验收版本，未进行 Windows 代码签名。离线安装仍需已启用硬件虚拟化及 Windows 虚拟机监控程序平台。
"@
[IO.File]::WriteAllText("$bundle\安装说明.txt",$hint,[Text.UTF8Encoding]::new($true))
$files=Get-ChildItem -LiteralPath $bundle -Recurse -File|Sort-Object FullName
$sums=foreach($item in $files){
    $p=$item.FullName.Substring($bundle.Length+1).Replace('\','/')
    "$(Get-ArtifactHash $item.FullName) *$p"
}
[IO.File]::WriteAllLines("$bundle\SHA256SUMS.txt",[string[]]$sums,[Text.UTF8Encoding]::new($false))

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip="$new\$artifact.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($bundle,$zip,[IO.Compression.CompressionLevel]::NoCompression,$false,[Text.Encoding]::UTF8)
$reader=[IO.Compression.ZipFile]::OpenRead($zip)
$expected=@{}
Get-ChildItem -LiteralPath $bundle -Recurse -File |ForEach-Object{
    $p=$_.FullName.Substring($bundle.Length+1).Replace('\','/')
    $expected[$p]=Get-ArtifactHash $_.FullName
}
try {
    foreach($entry in $reader.Entries) {
        $name=$entry.FullName.Replace('\','/')
        if (!$expected.ContainsKey($name)){throw "Unexpected ZIP entry $name"}
        $s=$entry.Open()
        $sha=[Security.Cryptography.SHA256]::Create()
        try {$actual=[BitConverter]::ToString($sha.ComputeHash($s)).Replace('-','').ToLowerInvariant()}finally{$s.Dispose();$sha.Dispose()}
        if($actual -cne $expected[$name]){throw "ZIP verification failed for $name"}
        $expected.Remove($name)
    }
    if ($expected.Count -ne 0){throw 'Missing ZIP content.'}
}finally{$reader.Dispose()}
$archiveHash=Get-ArtifactHash $zip
[IO.File]::WriteAllText("$zip.sha256","$archiveHash *$artifact.zip",[Text.Encoding]::ASCII)
$changes=@(Compare-Object $records @(Read-StageRecords) -Property Path,SHA256)
if ($changes.Count){throw 'The prepared source changed while building. Inspect the staged files.'}
[IO.File]::Copy($baseline,"$release\baseline-$version.csv",$true)
$ready=[IO.Directory]::CreateDirectory("$new\verified").FullName
[IO.Directory]::Move($bundle,"$ready\$artifact")
[IO.File]::Move($zip,"$ready\$artifact.zip")
[IO.File]::Move("$zip.sha256","$ready\$artifact.zip.sha256")
[void][IO.Directory]::CreateDirectory((Split-Path -LiteralPath $output))
[IO.Directory]::Move($ready,$output)
[pscustomobject]@{ Launcher="$output\$artifact\$launcher"; Zip="$output\$artifact.zip"; SHA256=$archiveHash; Bytes=(Get-Item -LiteralPath "$output\$artifact.zip").Length; Baseline="$release\baseline-$version.csv" }
