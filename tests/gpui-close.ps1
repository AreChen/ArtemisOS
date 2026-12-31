# Test only a private copy plus a deterministic delayed bridge, never the installed emulator.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Desktop)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot\..").Path
$src=(Resolve-Path -LiteralPath $Desktop).Path
if (!$src.StartsWith("$repo\build\",[StringComparison]::OrdinalIgnoreCase) -or
    (Get-Item -LiteralPath $src).VersionInfo.InternalName -cne 'ArtemisOS') {
    throw 'Use a staged Rust desktop, never the installer or an installed application.'
}
$fixture="$repo\build\gpui-close-$([Guid]::NewGuid().ToString('N'))"
$bridge=[IO.Directory]::CreateDirectory("$fixture\update\frontend").FullName
$exe="$fixture\ArtemisOS.exe"
[IO.File]::Copy($src,$exe)
[IO.File]::Copy((Join-Path (Split-Path -LiteralPath $src) 'version.ini'),"$fixture\version.ini")
$source=@'
using System;
using System.IO;
using System.Threading;
public static class Worker {
    public static int Main(string[] args){
        if (args.Length!=3 || args[0]!="--control" || args[2]!="--manager") return 1;
        int hold = Int32.Parse(File.ReadAllText("delay.txt"));
        Console.WriteLine("{\"kind\":\"synced\"}");
        for (string line; (line=Console.ReadLine())!=null;) {
            if(line.Contains("\"quit\"")){
                if(!line.Contains("\"stop-workspace\"")) return 3;
                File.WriteAllText("closing."+hold,"1");
                Thread.Sleep(hold);
                File.WriteAllText("finished."+hold,"1");
                return 0;
            }
        }
        return 2;
    }
}
'@
[IO.File]::WriteAllText("$fixture\worker.cs",$source)
& rtk proxy "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 "/out:$bridge\ArtemisFrontend.exe" "$fixture\worker.cs"
if($LASTEXITCODE){throw 'Could not build fixture'}
if(!('ArtemisCloseProbe' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ArtemisCloseProbe {
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
'@
}
foreach($delay in 0,7400) {
    [IO.File]::WriteAllText("$fixture\delay.txt","$delay")
    $wrapper=Start-Process -FilePath rtk -WindowStyle Hidden -ArgumentList @('proxy',('"'+$exe+'"'),'--manager') -PassThru
    $t=[Diagnostics.Stopwatch]::StartNew()
    do {
        $ui=Get-Process -Name ArtemisOS -ErrorAction Ignore|Where-Object {
            $_.Path -eq $exe -and $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle.Contains('多开工作台')
        }|Select-Object -First 1
        if($ui){break}
        if($wrapper.HasExited){throw 'Fixture desktop failed to start'}
        Start-Sleep -Milliseconds 50
    }while($t.ElapsedMilliseconds -lt 12000)
    if(!$ui){throw 'No matching desktop'}
    $handle=$ui.MainWindowHandle
    [void][ArtemisCloseProbe]::SetWindowPos($handle,[IntPtr]::Zero,-8200,65,0,0,21)
    Start-Sleep -Milliseconds 720
    if($ui.HasExited -or $ui.Path -ne $exe){throw 'Fixture desktop no longer available'}
    $t.Restart()
    [void][ArtemisCloseProbe]::PostMessageW($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
    if ($delay) {
        if ($ui.WaitForExit(3660) -or !(Test-Path "$fixture\closing.$delay")) {throw 'The graceful close did not wait for the slow bridge'}
        if ($ui.Path -ne $exe -or $ui.MainWindowHandle -ne $handle){throw 'Wrong test window'}
        $t.Restart()
        [void][ArtemisCloseProbe]::PostMessageW($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
    }
    if (!$ui.WaitForExit(2600)) {throw "Workspace blocked on a closing view (delay $delay)"}
    $elapsed=$t.ElapsedMilliseconds
    if ($delay -and (Test-Path "$fixture\finished.$delay")) {throw 'The desktop waited on the controller'}
    $t.Restart()
    while(!(Test-Path "$fixture\finished.$delay") -and $t.ElapsedMilliseconds -lt 10000){Start-Sleep -Milliseconds 100}
    if (!(Test-Path "$fixture\finished.$delay")) {throw 'Controller did not finish gracefully'}
    # rtk can retain the child's stdio until the last worker exits.
    if (!$wrapper.WaitForExit(3000) -or $wrapper.ExitCode -ne 0){throw "Fixture exited with $($wrapper.ExitCode)"}
    "PASS close latency $elapsed ms on last close request, simulated detach delay $delay ms."
}
