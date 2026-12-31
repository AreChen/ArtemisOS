$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root ('build\startup-' + [Guid]::NewGuid().ToString('N').Substring(0, 12))
[void][IO.Directory]::CreateDirectory($work)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'desktop\frontend') -File -Filter '*.cs' | ForEach-Object FullName)
$test = Join-Path $work 'startup-tests.exe'
& rtk proxy $compiler /nologo /target:exe /platform:x64 /main:PreviewStartupFailureTests ("/out:" + $test) /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.Web.Extensions.dll @sources (Join-Path $PSScriptRoot 'preview-startup-failure-tests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Startup regression tests did not compile.' }
& rtk proxy $test (Join-Path $work 'fixture')
if ($LASTEXITCODE -ne 0) { throw 'Startup regression tests failed.' }
