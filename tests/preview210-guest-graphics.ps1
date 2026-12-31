$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$parent = [IO.Path]::GetFullPath((Join-Path $root 'build'))
$fixture = Join-Path $parent ('preview210-guest-graphics-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path $fixture 'guest graphics tests.exe'
try {
    $sources = @('FrontendCore.cs', 'PreviewGuest.cs', 'PreviewGraphics.cs', 'PreviewAdbRegistration.cs') |
        ForEach-Object { Join-Path $root ('desktop\frontend\' + $_) }
    & rtk proxy $compiler /nologo /target:exe /langversion:5 /warnaserror /r:System.Management.dll "/out:$exe" @sources (Join-Path $PSScriptRoot 'preview210-guest-graphics-tests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'The native guest and graphics tests did not compile.' }
    & rtk proxy $exe $fixture
    if ($LASTEXITCODE -ne 0) { throw 'The native guest and graphics tests failed.' }
} finally {
    $resolved = [IO.Path]::GetFullPath($fixture)
    if (!$resolved.StartsWith($parent.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
