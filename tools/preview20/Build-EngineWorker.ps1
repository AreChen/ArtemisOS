[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..").Path
$src=Join-Path $root 'desktop\frontend'
$dir=[IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
if (!$dir.StartsWith("$root\build\",[StringComparison]::OrdinalIgnoreCase)){ throw 'Use a separate build directory.' }
$exe=Join-Path $dir 'ArtemisFrontend.exe'
$names='Program','FrontendCore','FrontendSession','NativeWindow','PreviewRuntime','HostHardware','InstanceHost','PreviewSettings','DisplayRecovery','PreviewGraphics','PreviewGuest','PreviewProcess','PreviewAdbRegistration','PreviewUpdateChannel'
$sources=@("$root\desktop\engine\EngineMain.cs","$root\desktop\engine\InstanceHealth.cs")+@($names|ForEach-Object{ "$src\$_.cs" })
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags=@('/nologo','/define:ARTEMIS_ENGINE','/langversion:5','/target:exe','/platform:x64','/optimize+',
    '/main:ArtemisOS.Frontend.EngineMain',"/out:$exe","/win32manifest:$src\frontend.manifest",
    '/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Management.dll','/r:System.Web.Extensions.dll')
& rtk proxy $compiler @flags @sources
if ($LASTEXITCODE -ne 0) {throw 'Engine worker failed to build.'}
Get-Item -LiteralPath $exe
