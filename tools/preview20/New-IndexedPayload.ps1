[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppRoot,
      [Parameter(Mandatory)][string]$Archive,
      [Parameter(Mandatory)][string]$RemovalList,
      [string]$PackedSource)
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot\..\..").Path
$target="$project\build\installer-target"
$worker="$target\release\artemis-files.exe"
Push-Location "$project\desktop\installer-core"
try {
    & rtk proxy cargo build --offline --locked --release --target-dir $target | Out-Host
    if ($LASTEXITCODE){throw 'Installer worker compilation failed'}
} finally {Pop-Location}
if ($PackedSource) {
    [IO.File]::Copy((Resolve-Path -LiteralPath $PackedSource).Path,$Archive)
} else {
    & rtk proxy $worker pack $AppRoot $Archive | Out-Host
    if ($LASTEXITCODE){throw 'Packing failed'}
}
$reader=[IO.BinaryReader]::new([IO.File]::OpenRead($Archive))
try {
    $end=$reader.BaseStream.Length-12
    $reader.BaseStream.Position=$end
    $length=$reader.ReadUInt64()
    if ($length -gt 8MB -or $length -gt $end -or [Text.Encoding]::ASCII.GetString($reader.ReadBytes(4)) -cne 'APF1'){throw 'Invalid payload trailer'}
    $reader.BaseStream.Position=$end-$length
    $table=$reader.ReadBytes($length)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $digest=[BitConverter]::ToString($sha.ComputeHash($table)).Replace('-','').ToLowerInvariant() } finally {$sha.Dispose()}
    $entries=[Text.Encoding]::UTF8.GetString($table) | ConvertFrom-Json
} finally {$reader.Dispose()}
$files=@{}
$dirs=@{}
$cursor=0L
$lines=[Collections.Generic.List[string]]::new()
$lines.Add('[UninstallDelete]')
foreach($entry in $entries) {
    $name=$entry.path
    if($name -cnotmatch '^(?:(?:licenses|sdk|preview|update)/[a-zA-Z0-9_.+/-]+|ArtemisOS\.exe|version\.ini)$' -or
        $name -match '/(?:\.{1,2}|)(?:/|$)' -or $files.ContainsKey($name) -or $entry.offset -ne $cursor -or
        $entry.packed -le 0 -or $entry.size -lt 0 -or $entry.sha -cnotmatch '^[a-f0-9]{64}$'){throw "Unexpected index entry: $name"}
    $cursor+=$entry.packed
    $files[$name]=$entry
    $rel=$name.Replace('/','\')
    $lines.Add('Type: files; Name: "{app}\'+$rel+'"')
    while($rel=[IO.Path]::GetDirectoryName($rel)){$dirs[$rel]=$true}
}
if($cursor -ne $end-$length -or $entries[-1].path -cne 'version.ini'){throw 'Incomplete payload'}
foreach($item in Get-ChildItem -LiteralPath $AppRoot -Recurse -File -Force) {
    $rel=$item.FullName.Substring($AppRoot.Length+1).Replace('\','/')
    $entry=$files[$rel]
    if(!$entry -or $entry.path -cne $rel -or $entry.size -ne $item.Length -or
        $entry.sha -ne (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash){throw "Stage mismatch: $rel"}
    $files.Remove($rel)
}
if($files.Count){throw 'Unexpected files in archive'}
foreach ($dir in ($dirs.Keys | Sort-Object Length -Descending)) {
    $lines.Add('Type: dirifempty; Name: "{app}\'+$dir+'"')
}
[IO.File]::WriteAllLines($RemovalList,$lines,[Text.UTF8Encoding]::new($true))
'/DIndexedPayload'
"/DFileWorker=$worker"
"/DIndexHash=$digest"
"/DIndexedRemoval=$RemovalList"
