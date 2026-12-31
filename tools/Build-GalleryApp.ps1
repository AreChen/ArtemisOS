[CmdletBinding()]
param(
    [string]$AndroidSdk = (Join-Path $env:LOCALAPPDATA 'Android\Sdk'),
    [string]$KeyDirectory = (Join-Path $env:LOCALAPPDATA 'ArtemisOS-Dev\gallery-signing'),
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\stage\update\frontend\guest\Gallery.apk'),
    [switch]$InitializeSigningKey
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$project = Split-Path -Parent $PSScriptRoot
$app = Join-Path $project 'android\gallery'
$tools = Join-Path $AndroidSdk 'build-tools\35.0.0'
$androidJar = Join-Path $AndroidSdk 'platforms\android-35\android.jar'
$aapt = Join-Path $tools 'aapt.exe'
$d8 = Join-Path $tools 'd8.bat'
$zipalign = Join-Path $tools 'zipalign.exe'
$apksigner = Join-Path $tools 'apksigner.bat'
foreach ($file in @($aapt, $d8, $zipalign, $apksigner, $androidJar)) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing Android build dependency: $file" }
}

function Invoke-BuildTool([string]$Program, [string[]]$Arguments) {
    & rtk proxy $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
}

$keystore = Join-Path $KeyDirectory 'artemisos-gallery.p12'
$passwordFile = Join-Path $KeyDirectory 'apk-password.dpapi'
$alias = 'artemisos-gallery'
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
$passwordVariable = 'ARTEMISOS_GALLERY_SIGNING_PASSWORD'
$hasKeystore = Test-Path -LiteralPath $keystore -PathType Leaf
$hasPassword = Test-Path -LiteralPath $passwordFile -PathType Leaf
if ($hasKeystore -ne $hasPassword) { throw 'The gallery signing directory has an incomplete identity. Restore its missing file.' }
if (!$hasKeystore -and !$InitializeSigningKey) {
    throw 'The gallery signing identity is missing. Use -InitializeSigningKey for the first build on the signing machine.'
}

$build = Join-Path $project ('build\gallery-apk-' + [guid]::NewGuid().ToString('N'))
$classes = Join-Path $build 'classes'
$dex = Join-Path $build 'dex'
$generated = Join-Path $build 'generated'
foreach ($directory in @($classes, $dex, $generated)) { [void][IO.Directory]::CreateDirectory($directory) }
$unsigned = Join-Path $build 'unsigned.apk'
$aligned = Join-Path $build 'aligned.apk'
$signed = Join-Path $build 'ArtemisGallery.apk'
Invoke-BuildTool $aapt @('package', '-f', '-M', (Join-Path $app 'AndroidManifest.xml'), '-S', (Join-Path $app 'res'),
    '-I', $androidJar, '-J', $generated, '-F', $unsigned)
$java = @(Get-ChildItem -LiteralPath @((Join-Path $app 'src'), $generated) -File -Recurse -Filter '*.java' |
    ForEach-Object FullName)
Invoke-BuildTool 'javac.exe' (@('--release', '8', '-encoding', 'UTF-8', '-classpath', $androidJar, '-d', $classes) + $java)
$classFiles = @(Get-ChildItem -LiteralPath $classes -File -Recurse -Filter '*.class' | ForEach-Object FullName)
Invoke-BuildTool $d8 (@('--min-api', '35', '--lib', $androidJar, '--output', $dex) + $classFiles)
Push-Location -LiteralPath $dex
try { Invoke-BuildTool $aapt @('add', $unsigned, 'classes.dex') } finally { Pop-Location }
Invoke-BuildTool $zipalign @('-f', '4', $unsigned, $aligned)

$oldPassword = [Environment]::GetEnvironmentVariable($passwordVariable, 'Process')
$passwordBytes = $null
try {
    if (!$hasKeystore) {
        [void][IO.Directory]::CreateDirectory($KeyDirectory)
        $random = [byte[]]::new(32)
        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        try {
            $rng.GetBytes($random)
            $passwordBytes = [Text.Encoding]::UTF8.GetBytes([Convert]::ToBase64String($random))
        } finally {
            [Array]::Clear($random, 0, $random.Length)
            $rng.Dispose()
        }
        $pending = $keystore + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
        $pendingPassword = $pending + '.dpapi'
        [Environment]::SetEnvironmentVariable($passwordVariable, [Text.Encoding]::UTF8.GetString($passwordBytes), 'Process')
        try {
            Invoke-BuildTool 'keytool.exe' @('-genkeypair', '-storetype', 'PKCS12', '-keystore', $pending, '-alias', $alias,
                '-keyalg', 'RSA', '-keysize', '3072', '-validity', '10000', '-dname', 'CN=ArtemisOS Gallery', "-storepass:env", $passwordVariable)
            [IO.File]::WriteAllBytes($pendingPassword, [Security.Cryptography.ProtectedData]::Protect($passwordBytes, $null, $scope))
            [IO.File]::Move($pending, $keystore)
            [IO.File]::Move($pendingPassword, $passwordFile)
        } finally {
            if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) }
        }
    } else {
        $passwordBytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($passwordFile), $null, $scope)
    }
    [Environment]::SetEnvironmentVariable($passwordVariable, [Text.Encoding]::UTF8.GetString($passwordBytes), 'Process')
    Invoke-BuildTool $apksigner @('sign', '--v4-signing-enabled', 'false', '--ks', $keystore, '--ks-key-alias', $alias,
        '--ks-pass', "env:$passwordVariable", '--out', $signed, $aligned)
} finally {
    [Environment]::SetEnvironmentVariable($passwordVariable, $oldPassword, 'Process')
    if ($passwordBytes) { [Array]::Clear($passwordBytes, 0, $passwordBytes.Length) }
}
Invoke-BuildTool $apksigner @('verify', $signed)
Invoke-BuildTool $zipalign @('-c', '4', $signed)
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $output))
[IO.File]::Copy($signed, $output, $true)
Get-Item -LiteralPath $output
