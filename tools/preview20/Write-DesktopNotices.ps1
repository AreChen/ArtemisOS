[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination,[switch]$Installer)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..").Path
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (!$target.StartsWith("$root\build\",[StringComparison]::OrdinalIgnoreCase) -and
    !$target.StartsWith("$root\dist\",[StringComparison]::OrdinalIgnoreCase)){throw 'Expected a local build or dist target.'}
$homePath=if($env:CARGO_HOME){$env:CARGO_HOME}else{Join-Path $env:USERPROFILE '.cargo'}
$store=(Get-Item -Path "$homePath\registry\src\*\gpui-fast-0.1.24" | Select-Object -First 1).Parent.FullName
$files=[System.Collections.Generic.List[string]]::new()
$lines=[System.Collections.Generic.List[string]]::new()
$lines.Add('ArtemisOS 17 / Windows desktop dependency notices')
$lines.Add('The component names, versions, license identifiers and repositories below are from the resolved Rust packages. License and notice texts are included from the local package sources where supplied.')
$lines.Add('')
$crate=if($Installer){'installer-core'}else{'artemis-ui'}
Push-Location -LiteralPath "$root\desktop\$crate"
try{
    $tree=& rtk proxy cargo tree --offline --locked --edges normal --prefix none --format '{p}|{l}|{r}'
    if($LASTEXITCODE){throw 'Cannot enumerate desktop dependencies.'}
}finally{Pop-Location}
$records=@{}
foreach ($row in $tree) {
    if ($row -match '^([a-zA-Z0-9_-]+) v([a-zA-Z0-9.+_-]+)\|([^|]*)\|(.*)$'){
        $name=$Matches[1]
        if ($name -eq 'artemis-files'){continue}
        $version=$Matches[2]
        $records["$name-$version"]="$name $version  /  $($Matches[3])  /  $($Matches[4] -replace ' \(\*\)$','')"
    }
}
if ($Installer) {
    if (!$records.ContainsKey('zstd-0.13.3')){throw 'Missing Zstandard metadata'}
} elseif (!$records.ContainsKey('gpui-kit-1.0.0') -or !$records.ContainsKey('gpui-fast-0.1.24') -or !$records.ContainsKey('gpui-ce-motion-0.4.0')){
    throw 'Dependency metadata incomplete. Inspect pinned GPUI packages.'
}
foreach ($key in ($records.Keys|Sort-Object)) {
    $lines.Add($records[$key])
    $dir=Join-Path $store $key
    if ($key -like 'zstd-sys-*'){$files.Add("$dir\zstd\LICENSE")}
    if(!(Test-Path -LiteralPath $dir -PathType Container)){throw "Missing cached package $key"}
    foreach($file in (Get-ChildItem -LiteralPath $dir -File | Where-Object {
        $_.Name -match '^(?:NOTICE|COPYING|LICEN[SC]E|UNLICENSE)(?:[-._].*)?$' -and $_.Length -lt 200KB
    }|Sort-Object Name)){
        $files.Add($file.FullName)
    }
}
foreach ($file in $files) {
    $lines.Add('')
    $lines.Add(('-------------------- ' + $file.Substring($store.Length+1).Replace('\','/') + ' --------------------'))
    $lines.Add([IO.File]::ReadAllText($file).Trim())
}
[void][IO.Directory]::CreateDirectory((Split-Path -LiteralPath $target))
[IO.File]::WriteAllLines($target,$lines,[Text.UTF8Encoding]::new($false))
Write-Host "Recorded $($records.Count) Rust packages, $($files.Count) local license and notice files."
