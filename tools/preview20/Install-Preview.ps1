[CmdletBinding()]
param(
    [ValidateSet('auto','hardware','software','vulkan','vulkan_intel','vulkan_amd','lavapipe')][string]$Graphics = 'auto',
    [switch]$Headless,
    [switch]$PrepareOnly
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1')
$tar = Join-Path ([Environment]::SystemDirectory) 'tar.exe'
if (![IO.File]::Exists($tar)) { throw 'The offline preview requires Windows tar.exe (Windows 10 version 1803 or newer).' }
$archives = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'payload.json') -Raw | ConvertFrom-Json
foreach ($archive in $archives) {
    $destination = Join-Path $PSScriptRoot $archive.destination
    $entry = Join-Path $destination $archive.directory
    $marker = Join-Path $entry '.artemis-preview-payload'
    if ([IO.File]::Exists($marker) -and [IO.File]::ReadAllText($marker) -ceq $archive.sha256) { continue }
    if ([IO.Directory]::Exists($entry)) { throw "An existing payload directory has no matching install marker: $entry" }

    $source = Join-Path $PSScriptRoot $archive.file
    $stream = [IO.FileStream]::new($source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read, 1048576, [IO.FileOptions]::SequentialScan)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose(); $stream.Dispose() }
    if ($hash -cne $archive.sha256) {
        throw "Preview payload SHA-256 does not match: $($archive.file)"
    }
    Write-Host "Unpacking $($archive.file)"
    $staging = Join-Path $PSScriptRoot ('.extract-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($staging)
    & $tar -xf $source -C $staging
    if ($LASTEXITCODE -ne 0) { throw "Preview payload extraction failed: $($archive.file)" }
    $extracted = Join-Path $staging $archive.directory
    [IO.File]::WriteAllText((Join-Path $extracted '.artemis-preview-payload'), $archive.sha256)
    [void][IO.Directory]::CreateDirectory($destination)
    [IO.Directory]::Move($extracted, $entry)
    [IO.Directory]::Delete($staging, $false)
}

if (!$PrepareOnly) {
    . (Join-Path $PSScriptRoot 'settings.ps1')
    . (Join-Path $PSScriptRoot 'Preview-Settings.ps1')
    $preferences = Get-ArtemisPreviewPreferences $PSScriptRoot
    if (!$Headless -and $Graphics -eq 'auto' -and $preferences.Frontend -eq 'artemis') {
        $frontend = Join-Path $PSScriptRoot 'update\frontend\ArtemisFrontend.exe'
        if (![IO.File]::Exists($frontend)) { throw 'Missing ArtemisOS custom frontend. Re-extract the full package.' }
        Start-Process -FilePath $frontend -ArgumentList '--preview', '--port', '5584', '--root', ('"' + $PSScriptRoot + '"')
    } else {
        & (Join-Path $PSScriptRoot 'Start-ArtemisOS20.ps1') -Graphics $Graphics -Headless:$Headless
    }
}
