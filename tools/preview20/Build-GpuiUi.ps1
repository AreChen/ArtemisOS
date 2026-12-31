[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Payload,
    [ValidatePattern('^Artemis2Test-[a-zA-Z0-9-]{4,42}$')][string]$FixtureId,
    [switch]$Offline
)
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot\..\..").Path
$ui="$project\desktop\artemis-ui"
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (!$dest.StartsWith("$project\build\",[StringComparison]::OrdinalIgnoreCase) -and
    !$dest.StartsWith("$project\dist\",[StringComparison]::OrdinalIgnoreCase)) {throw 'Use a separate build or dist directory.'}
if ($FixtureId -and !$dest.StartsWith("$project\build\",[StringComparison]::OrdinalIgnoreCase)) {throw 'Fixtures must be built in build/.'}
. "$project\stage\update\core.ps1"
Assert-UpdatePathSafe $dest
$keys='CARGO_TARGET_DIR','CARGO_BUILD_JOBS','ARTEMIS_ENGINE_SHA','ARTEMIS_PAYLOAD_SHA','ARTEMIS_PAYLOAD_SIZE','ARTEMIS_TEST_PRODUCT'
$saved=@{}
foreach($key in $keys){$saved[$key]=[Environment]::GetEnvironmentVariable($key)}
$version=[regex]::Match([IO.File]::ReadAllText("$ui\Cargo.toml"),'(?m)^version = "(\d+\.\d+\.\d+)"').Groups[1].Value
if (!$version) {throw 'Missing GPUI version'}
Push-Location -LiteralPath $ui
try {
    $env:CARGO_TARGET_DIR="$project\build\gpui-target"
    $env:CARGO_BUILD_JOBS='10'
    foreach($key in $keys[2..5]){Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue}
    if ($FixtureId){ $env:ARTEMIS_TEST_PRODUCT=$FixtureId }
    if ($Payload) {
        $payloadRoot=(Resolve-Path -LiteralPath $Payload).Path
        $base="$payloadRoot\ArtemisOS-Offline-Installer-$version"
        $env:ARTEMIS_ENGINE_SHA=(Get-FileHash -LiteralPath "$base.exe" -Algorithm SHA256).Hash
        $env:ARTEMIS_PAYLOAD_SHA=(Get-FileHash -LiteralPath "$base-1.bin" -Algorithm SHA256).Hash
        $env:ARTEMIS_PAYLOAD_SIZE=[string](Get-Item -LiteralPath "$base-1.bin").Length
    }
    $buildArgs=@('build','--release','--locked')
    if ($Payload){$buildArgs+=@('--features','installer')}
    if ($Offline){$buildArgs+='--offline'}
    & rtk proxy cargo @buildArgs
    if ($LASTEXITCODE -ne 0){throw 'Rust frontend failed to build.'}
    $binary="$env:CARGO_TARGET_DIR\release\artemis-ui.exe"
    if ((Get-Item -LiteralPath $binary).VersionInfo.ProductVersion -ne $version){throw 'Unexpected PE version'}
    $kind=if($Payload){'ArtemisOS-Setup'}else{'ArtemisOS'}
    if ((Get-Item -LiteralPath $binary).VersionInfo.InternalName -cne $kind){throw 'Wrong installer/desktop build role'}
    [void][IO.Directory]::CreateDirectory((Split-Path -LiteralPath $dest))
    Copy-Item -LiteralPath $binary -Destination $dest -Force
    Get-Item -LiteralPath $dest
}finally{
    foreach($key in $keys){
        if($null -eq $saved[$key]){Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue}
        else{[Environment]::SetEnvironmentVariable($key,$saved[$key])}
    }
    Pop-Location
}
