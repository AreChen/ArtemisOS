# Read-only host capability collection. Requires Windows x64 and PowerShell 7.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7 -or ![Environment]::Is64BitProcess) {
    throw 'Run with 64-bit PowerShell 7; this collector does not change host settings.'
}
if (!('Artemis.Diagnostics.WhpReadOnly' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace Artemis.Diagnostics {
    public static class WhpReadOnly {
        [DllImport("WinHvPlatform.dll", ExactSpelling=true)]
        public static extern int WHvGetCapability(uint code, [In, Out] byte[] buffer, uint size, out uint written);
    }
}
'@
}
$codes = [ordered]@{
    HypervisorPresent=0; Features=1; ExtendedVmExits=2; ProcessorVendor=0x1000
    ProcessorFeatures=0x1001; ProcessorXsaveFeatures=0x1003
    ProcessorClockFrequency=0x1004; InterruptClockFrequency=0x1005
    ProcessorFeaturesBanks=0x1006; SyntheticProcessorFeaturesBanks=0x1008
    ProcessorPerfmonFeatures=0x1009; PhysicalAddressWidth=0x100A
}
$capabilities = foreach ($entry in $codes.GetEnumerator()) {
    $bufferSize = switch ($entry.Key) {
        ProcessorFeaturesBanks { 24 }
        SyntheticProcessorFeaturesBanks { 16 }
        default { 256 }
    }
    $buffer = [byte[]]::new($bufferSize)
    # SDK WinHvPlatformDefs.h: count and reserved precede the 64-bit banks.
    if ($entry.Key -eq 'ProcessorFeaturesBanks') { [BitConverter]::GetBytes([uint32]2).CopyTo($buffer,0) }
    if ($entry.Key -eq 'SyntheticProcessorFeaturesBanks') { [BitConverter]::GetBytes([uint32]1).CopyTo($buffer,0) }
    [uint32]$written = 0
    $result = [Artemis.Diagnostics.WhpReadOnly]::WHvGetCapability($entry.Value, $buffer, $buffer.Length, [ref]$written)
    [pscustomobject]@{
        Name=$entry.Key; Code=('0x{0:X8}' -f $entry.Value); HRESULT=('0x{0:X8}' -f $result)
        BytesWritten=$written
        RawLittleEndian=$(if ($result -eq 0 -and $written -gt 0 -and $written -le $buffer.Length) { [Convert]::ToHexString($buffer[0..($written-1)]) } else { $null })
        UInt64=$(if ($result -eq 0 -and $written -eq 8) { [BitConverter]::ToUInt64($buffer,0) } else { $null })
        Banks=$(if ($result -eq 0 -and $entry.Key -like '*FeaturesBanks' -and $written -ge 16) {
            for ($offset=8; $offset -lt [Math]::Min($written,$buffer.Length); $offset+=8) {
                '0x{0:X16}' -f [BitConverter]::ToUInt64($buffer,$offset)
            }
        } else { $null })
    }
}
$cpuid = foreach ($leaf in @(0,1,7,0x40000000,0x40000001,0x40000003,0x40000004)) {
    $registers = [System.Runtime.Intrinsics.X86.X86Base]::CpuId($leaf,0)
    [pscustomobject]@{ Leaf=('0x{0:X8}' -f $leaf); Subleaf=0
        EAX=$registers.Item1.ToString('X8').Insert(0,'0x'); EBX=$registers.Item2.ToString('X8').Insert(0,'0x')
        ECX=$registers.Item3.ToString('X8').Insert(0,'0x'); EDX=$registers.Item4.ToString('X8').Insert(0,'0x') }
}
$windows = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$componentPaths = @("$env:WINDIR\System32\WinHvPlatform.dll", "$env:WINDIR\System32\WinHvEmulation.dll", "$env:WINDIR\System32\ntoskrnl.exe")
$components = foreach ($path in $componentPaths) {
    $file = Get-Item -LiteralPath $path
    [pscustomobject]@{ Name=$file.Name; FileVersion=$file.VersionInfo.FileVersion; SHA256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
}
$result = [ordered]@{
    CollectedAt=[DateTimeOffset]::Now.ToString('o')
    Method='Read-only WHvGetCapability, host CPUID, selected CIM/registry fields and file hashes. No VM partition creation or system changes.'
    Windows=[ordered]@{ DisplayVersion=$windows.DisplayVersion; Build=$windows.CurrentBuildNumber; UBR=$windows.UBR }
    CPU=@(Get-CimInstance Win32_Processor | Select-Object Name,NumberOfCores,NumberOfLogicalProcessors,VirtualizationFirmwareEnabled,VMMonitorModeExtensions,SecondLevelAddressTranslationExtensions)
    Computer=Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer,Model,HypervisorPresent
    BIOS=Get-CimInstance Win32_BIOS | Select-Object SMBIOSBIOSVersion,ReleaseDate
    OptionalFeatures=@(Get-CimInstance Win32_OptionalFeature -Filter "Name='HypervisorPlatform' OR Name='Microsoft-Hyper-V-All' OR Name='Microsoft-Hyper-V-Hypervisor' OR Name='VirtualMachinePlatform'" | Select-Object Name,InstallState)
    DeviceGuard=Get-CimInstance -Namespace root\Microsoft\Windows\DeviceGuard -ClassName Win32_DeviceGuard | Select-Object VirtualizationBasedSecurityStatus,SecurityServicesConfigured,SecurityServicesRunning
    Components=$components; Capabilities=@($capabilities); HostVisibleCPUID=@($cpuid)
    Limitation='Host-visible CPUID is not guest CPUID. Unsupported/failed capabilities are retained as HRESULTs, not inferred as disabled.'
}
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
[IO.File]::WriteAllText($destination,($result | ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
$destination
