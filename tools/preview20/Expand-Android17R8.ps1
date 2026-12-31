param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
if((Get-FileHash -LiteralPath $Archive).Hash -ne '75ED072B88F9BB7EDDE0E3D22427DEDDBDAD8BE168B058A79269B55DE40F6F25'){
    throw 'Wrong API 37.0 Google APIs x86_64 revision 8 archive.'
}
if(Test-Path -LiteralPath $Destination){ throw 'Use a new staging directory for the system image.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Archive).Path,$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination))
# The pinned Google R08 ZIP internally declares Pkg.Revision=7. Preserve it.
# The official archive digest above identifies the distribution, not that field.
if((Get-Content -LiteralPath "$Destination\x86_64\source.properties") -notcontains 'Pkg.Revision=7'){throw 'Unexpected embedded R08 metadata.'}
