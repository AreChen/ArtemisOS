[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppRoot,
    [ValidatePattern('^Artemis2Test-[a-zA-Z0-9-]{4,42}$')][string]$FixtureId,
    [switch]$Offline)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path "$PSScriptRoot\..\..").Path
$app = (Resolve-Path -LiteralPath $AppRoot).Path
if (!$app.StartsWith("$project\build\",[StringComparison]::OrdinalIgnoreCase) -or
    !(Test-Path -LiteralPath "$app\update\frontend\guest\Gallery.apk") -or
    (Test-Path -LiteralPath "$app\avd") -or (Test-Path -LiteralPath "$app\instances")) {
    throw 'Use a separate clean build root containing the SDK, preview payload and packaged frontend assets.'
}
. "$project\stage\update\core.ps1"
Assert-UpdatePathSafe $app
if ([IO.File]::ReadAllLines("$app\version.ini") -cnotcontains '[ArtemisOS-20-Preview]' -or
    [version](Get-UpdateVersion $app) -lt [version]'2.4.0') { throw 'Expected an Android 17 workspace release.' }
$compiled = Join-Path (Split-Path -Parent $app) 'compiled'
if ([version](Get-UpdateVersion $app) -ge [version]'2.5.0') {
    $arg=@{ Destination="$app\ArtemisOS.exe"; Offline=$Offline }
    if($FixtureId){$arg['FixtureId']=$FixtureId}
    & "$PSScriptRoot\Build-GpuiUi.ps1" @arg
    if ((Get-Item "$app\ArtemisOS.exe").VersionInfo.ProductVersion -ne (Get-UpdateVersion $app)) {
        throw 'App version.ini and Cargo.toml must match.'
    }
    & "$PSScriptRoot\Build-EngineWorker.ps1" -OutputDirectory $compiled
    Assert-UpdatePathSafe "$app\update\frontend\ArtemisFrontend.exe"
    Copy-Item -LiteralPath "$compiled\ArtemisFrontend.exe" -Destination "$app\update\frontend\ArtemisFrontend.exe" -Force
}else{
    & "$project\tools\Build-Frontend.ps1" -Android17 -OutputDirectory $compiled
    foreach ($dest in 'ArtemisOS.exe','update\frontend\ArtemisFrontend.exe') {
        Assert-UpdatePathSafe "$app\$dest"
        Copy-Item -LiteralPath "$compiled\ArtemisFrontend.exe" -Destination "$app\$dest" -Force
    }
}
foreach ($script in 'core.ps1','apply.ps1','bridge.ps1','windows-update.ps1','recovery.ps1','Check-Update.cmd') {
    Assert-UpdatePathSafe "$app\update\$script"
    Copy-Item -LiteralPath "$project\stage\update\$script" -Destination "$app\update\$script" -Force
}
Assert-UpdatePathSafe "$app\update\frontend\workspace-update.ps1"
Copy-Item -LiteralPath "$PSScriptRoot\Workspace-Update.ps1" -Destination "$app\update\frontend\workspace-update.ps1" -Force
