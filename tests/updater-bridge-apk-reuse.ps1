$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1') -ErrorAction Stop
$project = Split-Path -Parent $PSScriptRoot
$bridge = Join-Path $project 'stage\update\bridge.ps1'
$tokens = $null
$errors = $null
$syntax = [Management.Automation.Language.Parser]::ParseFile($bridge, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Failed to parse the OTA bridge.' }
foreach ($name in 'Get-BridgeInstalledApkHash', 'Test-BridgeInstalledApk') {
    $function = $syntax.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false)
    if (!$function) { throw 'The OTA bridge does not check whether the APK is already installed.' }
    . ([scriptblock]::Create($function.Extent.Text))
}

$Serial = 'emulator-5554'
$device = $Serial
$updatePackage = 'cn.artemisos.updater.android17'
$apk = Join-Path $project 'stage\update\ArtemisUpdate.apk'
$expectedHash = (Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash.ToLowerInvariant()
$installedPath = '/data/app/~~a-b==/cn.artemisos.updater.android17-a+b_0==/base.apk'
$mode = 'match'
function Invoke-BridgeAdb([string[]]$Arguments) {
    if (($Arguments -join ' ') -ceq "-s $Serial shell pm path --user 0 $updatePackage") {
        if ($mode -eq 'missing') { return @{Code=1; Output=''} }
        if ($mode -eq 'unsafe') { return @{Code=0; Output='package:/data/app/test;echo x/base.apk'} }
        return @{Code=0; Output="package:$installedPath"}
    }
    if (($Arguments -join ' ') -cne "-s $Serial shell sha256sum $installedPath" -or $mode -in @('missing','unsafe')) {
        throw 'Unexpected ADB command for installed updater inspection.'
    }
    $hash = if ($mode -eq 'mismatch') { '0' * 64 } else { $expectedHash }
    return @{Code=0; Output="$hash  $installedPath"}
}

if (!(Test-BridgeInstalledApk)) { throw 'An identical installed APK should be reusable without an installation.' }
foreach ($mode in 'missing','mismatch','unsafe') {
    if (Test-BridgeInstalledApk) { throw "The bridge accepted $mode APK metadata." }
}
Write-Host 'PASS: the OTA bridge reuses identical APKs and rejects missing, changed, or unsafe package metadata.'
