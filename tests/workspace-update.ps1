# A disposable, offline Android 17 install. No production signatures or AVDs.
param([switch]$DesktopHandoff)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $project ('build\ota-workspace-' + [guid]::NewGuid().ToString('N'))
$base = "$fixture\old"
$target = "$fixture\new"
$repo = "$fixture\repo"
$product = 'ArtemisOS-20-Preview'
$image = 'sdk/system-images/android-37.0/google_apis/x86_64'
$ascii = [Text.Encoding]::ASCII
$changed = @('ArtemisOS.exe','preview/engine/bin/qemu-system-x86_64.exe','preview/emulator/source.properties',
    "$image/system.img","$image/kernel-ranchu","$image/vendor.img",'update/frontend/guest/Gallery.apk',
    'update/bridge.ps1','update/ArtemisUpdate.apk','version.ini')
function Put-Fixture($file,$content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
    [IO.File]::WriteAllText($file,$content,$ascii)
}
foreach ($file in $changed) { Put-Fixture "$base\$file" "old-$file" }
foreach ($file in 'core.ps1','recovery.ps1','apply.ps1') {
    Copy-Item "$project\stage\update\$file" "$base\update\$file"
}
Copy-Item "$project\tools\preview20\Workspace-Update.ps1" "$base\update\frontend\workspace-update.ps1"
Put-Fixture "$base\version.ini" ("[$product]" + [Environment]::NewLine + 'Version=2.4.0')
Put-Fixture "$base\update\server.txt" 'https://example.invalid/ota/'
Put-Fixture "$base\$image/encryptionkey.img" 'seed'
Add-Type -AssemblyName System.Security
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new(2048)
$rsa.PersistKeyInCsp = $false
try {
    Put-Fixture "$base\update\trusted-key.xml" ($rsa.ToXmlString($false))
    $priv = [Text.Encoding]::UTF8.GetBytes($rsa.ToXmlString($true))
    [IO.File]::WriteAllBytes("$fixture\ota-private.dpapi",[Security.Cryptography.ProtectedData]::Protect($priv,$null,'CurrentUser'))
} finally { $rsa.Dispose(); if ($priv) { [array]::Clear($priv,0,$priv.Length) } }
Copy-Item $base $target -Recurse
foreach ($file in $changed) { Put-Fixture "$target\$file" "new-$file" }
if ($DesktopHandoff) {
    Put-Fixture "$fixture\probe.cs" @'
using System;
using System.IO;
public class RelaunchProbe {
    public static void Main(string[] arguments) {
        if (arguments.Length==1 && arguments[0]=="--manager")
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"reopened.txt"),"manager");
    }
}
'@
    & rtk proxy "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$target\ArtemisOS.exe" "$fixture\probe.cs"
    if ($LASTEXITCODE) { throw 'Cannot compile the relaunch probe.' }
}
Put-Fixture "$target\version.ini" ("[$product]" + [Environment]::NewLine + 'Version=2.4.1')
$protected = @('avd/userdata.img','data/preferences.ini','instances/04/avd/userdata.img','instances/02/data/preferences.ini')
foreach ($file in $protected) { Put-Fixture "$base\$file" "keep-$file" }
try {
    & "$project\tools\Publish-Update.ps1" -BaseRoot $base -TargetRoot $target -Repository $repo -KeyDirectory $fixture -Product $product -IncludeSdk
} finally { [IO.File]::Delete("$fixture\ota-private.dpapi") }
. "$base\update\core.ps1"
foreach ($blocked in $protected + @("$image/encryptionkey.img","$image/userdata.img","$image/data/local.prop",'preview/engine/../../avd/old','update/trusted-key.xml','update/server.txt')) {
    $rejected=$false
    try { [void](Get-UpdateTarget $base $blocked $product) } catch { $rejected=$true }
    if (!$rejected) { throw "Unsafe target $blocked" }
}
# Mock transport only. Use the real manifest parser, signature, hash, staging and apply code.
function Read-UpdateBytes([uri]$Uri,[int]$Maximum) {
    if ($Uri.AbsolutePath -notmatch '^/ota/manifests/preview20-(2\.4\.[01]\.(?:json|sig))$') { throw 'Wrong manifest URL' }
    return ,([IO.File]::ReadAllBytes("$repo\manifests\$($Matches[1])"))
}
function Open-UpdateResponse([uri]$Uri) {
    if ($Uri.AbsolutePath -notmatch '^/ota/objects/([0-9a-f]{64})$') { throw 'Wrong object URL' }
    $stream = [IO.File]::OpenRead("$repo\objects\$($Matches[1])")
    $reply = [pscustomobject]@{ContentLength=$stream.Length;Stream=$stream}
    $reply | Add-Member -MemberType ScriptMethod -Name GetResponseStream -Value { return $this.Stream }
    $reply | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.Stream.Dispose() }
    return $reply
}
$offer = Get-UpdateOffer $base $product
if ($offer.Manifest.files.Count -ne $changed.Count -or (Compare-Object $changed $offer.Manifest.files.path)) { throw 'Patch inventory mismatch' }
if ($DesktopHandoff) {
    # Only the isolated fixture reads from its local repository. The production
    # helper is unchanged and must recheck the manifest the user approved.
    $wire = @('$repo = Join-Path (Split-Path -Parent $root) ''repo''')
    foreach ($method in 'Read-UpdateBytes','Open-UpdateResponse') {
        $wire += "function $method {" + (Get-Command $method).Definition + "}"
    }
    [IO.File]::AppendAllText("$base\update\core.ps1",[Environment]::NewLine+($wire -join [Environment]::NewLine),$ascii)
    $helper = "$base\update\frontend\workspace-update.ps1"
    $oldModules = $env:PSModulePath
    try {
        $env:PSModulePath=$null
        $details = (& rtk proxy powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $helper -Mode Check) | ConvertFrom-Json
        if ($details.target -ne '2.4.1' -or !$details.bytes -or $details.digest -cne (Get-FileHash "$repo\manifests\2.4.0.json").Hash.ToLowerInvariant()) {
            throw 'Unexpected workspace check result.'
        }
        $bad = (& rtk proxy powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $helper -Mode Stage -Expected ('0'*64)) | ConvertFrom-Json
        if (!$bad.error -or $bad.stage) { throw 'An unapproved offer was staged.' }
        $good = (& rtk proxy powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $helper -Mode Stage -Expected $details.digest) | ConvertFrom-Json
        if ($good.stage -notmatch '^staged-[a-f0-9]{32}$') { throw "Helper staging failed: $($good.error)" }
        $stage = Join-Path "$base\data\update" $good.stage
    } finally { $env:PSModulePath=$oldModules }
    'PASS: Check and Stage use the approved signed offer, rejecting a different digest.'
} else {
    $stage = Stage-UpdateOffer $base $offer $product
}
$hash = (Get-FileHash "$stage\manifest.json").Hash.ToLowerInvariant()
function Invoke-Trial([string]$Digest,[bool]$Success) {
    $oldModules = $env:PSModulePath
    try {
        $env:PSModulePath=$null
        & rtk proxy powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$base\update\apply.ps1" -Staging $stage -ExpectedManifest $Digest -Serial emulator-5584 -Product $product -RequireClosed -NoRestart
        if (($LASTEXITCODE -eq 0) -ne $Success) { throw "Unexpected apply outcome $LASTEXITCODE" }
    } finally { $env:PSModulePath=$oldModules }
}
function Assert-Unchanged {
    foreach ($file in $changed) {
        if ($file -eq 'version.ini') { if ((Get-UpdateVersion $base) -ne '2.4.0') { throw 'Version changed' } }
        elseif ([IO.File]::ReadAllText("$base\$file") -cne "old-$file") { throw "Changed $file" }
    }
}
Invoke-Trial ('0'*64) $false
$original = [IO.File]::ReadAllBytes("$stage\manifest.sig")
Put-Fixture "$stage\manifest.sig" 'AAAA'
Invoke-Trial $hash $false
[IO.File]::WriteAllBytes("$stage\manifest.sig",$original)
$object = $offer.Manifest.files[0].sha256
Put-Fixture "$stage\$object" 'bad'
Invoke-Trial $hash $false
Copy-Item "$repo\objects\$object" "$stage\$object" -Force
Assert-Unchanged
'PASS: private paths, mismatched approved offer, signature and damaged payload rejected.'
# Hold the last non-version file against replacement while still permitting reads.
$locked = $offer.Manifest.files.Where({$_.path -ne 'version.ini'})[-1].path
$handle=[IO.File]::Open("$base\$locked",'Open','Read','Read')
try { Invoke-Trial $hash $false } finally { $handle.Dispose() }
if (!(Test-Path "$base\data\update\pending\recovered.flag")) { throw "Rollback not completed, inspect $fixture" }
Assert-Unchanged
'PASS: forced mid-install failure restores old version, runtime, system, UI and APKs.'
if ($DesktopHandoff) {
    # The previous owner has exited. Use real Windows PowerShell to run the final
    # handoff, apply in its worker process and reopen only the test launcher.
    $oldModules = $env:PSModulePath
    try {
        $env:PSModulePath=$null
        & rtk proxy powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$base\update\frontend\workspace-update.ps1" -Mode Apply -StageName (Split-Path -Leaf $stage) -Expected $hash -OwnerId 2147483647 -OwnerTicks 1
        if ($LASTEXITCODE) { throw 'Worker failed.' }
    } finally { $env:PSModulePath=$oldModules }
    for ($i=0;$i -lt 60 -and !(Test-Path "$base\reopened.txt");$i++) { Start-Sleep -Milliseconds 100 }
    if (!(Test-Path "$base\reopened.txt")) { throw 'The workspace was not reopened.' }
    'PASS: original workspace helper installed via worker, relaunched --manager.'
} else { Invoke-Trial $hash $true }
foreach ($file in $changed) {
    if ((Get-FileHash "$base\$file").Hash -ne (Get-FileHash "$target\$file").Hash) { throw "Wrong $file" }
}
foreach ($file in $protected) {
    if ([IO.File]::ReadAllText("$base\$file") -cne "keep-$file") { throw "User data changed: $file" }
}
if ((Test-Path $stage) -or (Get-UpdateOffer $base $product)) { throw 'Stale download or update offer' }
'PASS: 2.4.0 -> fixture 2.4.1 signature, per-file download, apply, per-instance data, cleanup and no-update check.'
