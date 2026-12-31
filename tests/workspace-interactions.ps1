$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$output = Join-Path $project ('build\workspace-interactions-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($output)
$frontend = Join-Path $project 'desktop\frontend'
$sources = @(Get-ChildItem -LiteralPath $frontend -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path $output 'workspace-interactions.exe'
$flags = @('/nologo', '/target:exe', '/platform:x64', '/langversion:5', '/main:WorkspaceInteractionTests',
    "/out:$exe", ("/win32manifest:" + (Join-Path $frontend 'frontend.manifest')),
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    '/r:System.Management.dll', '/r:System.Web.Extensions.dll')
& rtk proxy $compiler @flags @sources (Join-Path $PSScriptRoot 'workspace-interactions.cs')
if ($LASTEXITCODE -ne 0) { throw 'Workspace interaction tests did not compile.' }
& rtk proxy $exe
if ($LASTEXITCODE -ne 0) { throw 'Workspace interaction tests failed.' }
