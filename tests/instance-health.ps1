[CmdletBinding()]
param([string]$Adb, [ValidateRange(1,65535)][int]$Port=5043,
      [ValidatePattern('^127\.0\.0\.1:\d{4,5}$')][string]$Serial)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..").Path
$out=[IO.Directory]::CreateDirectory("$root\build\health-tests\$([guid]::NewGuid().ToString('N'))").FullName
$exe="$out\instance-health-tests.exe"
$sources=@(Get-ChildItem "$root\desktop\frontend" -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& rtk proxy $compiler /nologo /target:exe /platform:x64 /main:InstanceHealthTests ('/out:'+$exe) /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.Web.Extensions.dll @sources "$root\desktop\engine\InstanceHealth.cs" "$PSScriptRoot\instance-health-tests.cs"
if ($LASTEXITCODE){ throw 'Compilation failed.' }
& rtk proxy $exe "$out\fixture"
if ($LASTEXITCODE){ throw 'Health tests failed.' }
if ($Adb -and $Serial) {
    & rtk proxy $exe "$out\live" $Adb $Port $Serial
    if ($LASTEXITCODE){ throw 'Read-only device test failed.' }
}
