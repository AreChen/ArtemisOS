param(
    [string]$Compiler = (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    [switch]$FastStart
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$id = 'Artemis2Test-' + [guid]::NewGuid().ToString('N').Substring(0, 20)
$fixture = Join-Path $project ('build\' + $id)
$app = Join-Path $fixture 'App Stage'
$payload = Join-Path $fixture 'Payload Stage'
$portable = Join-Path $fixture 'Portable Preview'
$legacy = Join-Path $fixture 'ArtemisOS 1.x'
$other = Join-Path $fixture 'Other Directory'
$adbRelative = 'sdk\platform-tools\adb.exe'
$image = 'sdk\system-images\android-37.0\google_apis\x86_64'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\' + $id + '_is1'
$testProcesses = [Collections.Generic.List[Diagnostics.Process]]::new()

function Write-FixtureFiles([string]$Root, [string[]]$Names, [string]$Value = 'fixture payload') {
    foreach ($name in $Names) {
        $path = Join-Path $Root $name
        [void][IO.Directory]::CreateDirectory((Split-Path -LiteralPath $path))
        [IO.File]::WriteAllText($path, $Value)
    }
}

function Assert-Fixture([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw $Description }
    Write-Host "PASS $Description"
}

function Start-ProcessFixture([string]$Executable, [int]$Port = 0) {
    $rtk = (Get-Command rtk.exe).Source
    $arguments = @('proxy', ('"' + $Executable + '"'))
    if ($Port) { $arguments += @('-L', ('tcp:' + $Port), 'fork-server', 'server', '--reply-fd', '704') }
    else { $arguments += '--manager' }
    $imageName = [IO.Path]::GetFileName($Executable)
    $wrapper = Start-Process -FilePath $rtk -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $testProcesses.Add($wrapper)
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $child = Get-CimInstance Win32_Process -Filter "Name='$imageName' AND ParentProcessId=$($wrapper.Id)" |
            Where-Object ExecutablePath -eq $Executable
        if ($child) {
            $process = Get-Process -Id $child.ProcessId
            $testProcesses.Add($process)
            return $process
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "The isolated process did not start for $Executable."
}

Write-FixtureFiles $app @('update\frontend\assets\scrcpy.png', 'update\frontend\runtime\scrcpy.exe',
    'update\frontend\runtime\scrcpy-server', 'update\core.ps1', 'update\apply.ps1',
    'update\recovery.ps1', 'update\windows-update.ps1', 'update\Check-Update.cmd',
    'update\trusted-key.xml', 'update\server.txt', 'update\frontend\workspace-update.ps1')
[IO.File]::Copy((Join-Path $env:WINDIR 'System32\cmd.exe'), (Join-Path $app 'ArtemisOS.exe'))
[IO.File]::WriteAllLines((Join-Path $app 'version.ini'), @('[ArtemisOS-20-Preview]', 'Version=2.4.2'))
Write-FixtureFiles $payload @('preview\engine\emulator.exe','preview\engine\bin\qemu-system-x86_64.exe') 'embedded 17269585'
Write-FixtureFiles $payload @("$image\system.img", "$image\.artemis-preview-payload",
    'preview\emulator\emulator.exe', 'preview\emulator\.artemis-preview-payload',
    'sdk\platform-tools\adb-placeholder.txt', 'licenses\Android-SDK-License.txt',
    'licenses\Android-Emulator-Preview-License.txt', 'payload\api37-google-apis.zip', 'Start-Preview.vbs')
$adbFixtureSource = Join-Path $fixture 'AdbFixture.cs'
[IO.File]::WriteAllText($adbFixtureSource, 'static class AdbFixture { static void Main() { System.Threading.Thread.Sleep(120000); } }')
$adbFixture = Join-Path $payload $adbRelative
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& rtk proxy $csc /nologo /target:winexe /platform:x64 "/out:$adbFixture" $adbFixtureSource
Assert-Fixture ($LASTEXITCODE -eq 0) 'The dedicated ADB process fixture compiles.'
$foreignAdb = Join-Path $fixture 'Foreign ADB\adb.exe'
[void][IO.Directory]::CreateDirectory((Split-Path -LiteralPath $foreignAdb))
[IO.File]::Copy($adbFixture, $foreignAdb)

$retained = @('data\preferences.ini', 'avd\Example.avd\userdata.img', 'avd\Example.avd\encryptionkey.img.qcow2', 'avd\Example.avd\sdcard.emu.img.qcow2',
    'data\workspace-width.txt', 'instances\02\data\workspace-quality.txt',
    'instances\02\data\preferences.ini', 'instances\02\avd\ArtemisOS17_02.avd\userdata.img.qcow2',
    'instances\03\data\preferences.ini', 'instances\04\avd\ArtemisOS17_04.avd\userdata.img.qcow2')
Write-FixtureFiles $portable $retained 'user sentinel'
Write-FixtureFiles $portable @('update\server.txt') 'retired fixture channel'
[IO.File]::WriteAllLines((Join-Path $portable 'version.ini'), @('[ArtemisOS-20-Preview]', 'Version=2.2.1'))
Write-FixtureFiles $legacy @('version.ini') "[ArtemisOS]`r`nVersion=1.2.0`r`n"

$formatArgs = @('/DEmbeddedEngine')
if ($FastStart) { $formatArgs += '/DFastStart' }
& rtk proxy $Compiler /Q /DPreviewFixture @formatArgs "/DAppRoot=$app" "/DPayloadRoot=$payload" "/DPreviewAppId=$id" "/DPreviewName=$id" "/DPreviewDefaultDir=$id" "/O$fixture" (Join-Path $project 'installer-preview.iss')
Assert-Fixture ($LASTEXITCODE -eq 0) 'The production Inno source compiles with an isolated product identity.'
$setup = Join-Path $fixture 'ArtemisOS-Offline-Installer-2.4.2.exe'
$silent = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$uninstaller = Join-Path $portable 'unins000.exe'
try {
    $slices = @(Get-ChildItem -LiteralPath $fixture -Filter '*.bin' -File)
    if ($FastStart) {
        $slice = Join-Path $fixture ([IO.Path]::GetFileNameWithoutExtension($setup) + '-1.bin')
        Assert-Fixture ($slices.Count -eq 1 -and $slices[0].FullName -eq $slice -and $slices[0].Length -gt 0) 'Fast start has exactly one matching BIN.'
        # Keep the valid pair intact so the same build also exercises a successful upgrade.
        $broken = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Broken package')).FullName
        $testSetup = Join-Path $broken ([IO.Path]::GetFileName($setup))
        [IO.File]::Copy($setup, $testSetup)
        $missingLog = Join-Path $fixture 'missing-bin.log'
        & rtk proxy $testSetup @silent "/DIR=$portable" "/LOG=$missingLog"
        Assert-Fixture ($LASTEXITCODE -ne 0 -and ([IO.File]::ReadAllText($missingLog)).Contains('缺少安装数据文件')) 'A missing BIN is rejected explicitly before installation.'
        Assert-Fixture (!(Test-Path -LiteralPath $uninstallKey) -and !(Test-Path -LiteralPath $uninstaller) -and
            !(Test-Path -LiteralPath (Join-Path $portable 'preview')) -and
            (Get-Content -LiteralPath (Join-Path $portable 'version.ini')) -contains 'Version=2.2.1') 'Missing BIN leaves the existing version and registration untouched.'
        foreach ($name in $retained) {
            Assert-Fixture ([IO.File]::ReadAllText((Join-Path $portable $name)) -eq 'user sentinel') "Missing BIN preserves $name."
        }

        $bytes = [IO.File]::ReadAllBytes($slice)
        $offset = $bytes.Length -shr 1
        $bytes[$offset] = $bytes[$offset] -bxor 255
        [IO.File]::WriteAllBytes((Join-Path $broken ([IO.Path]::GetFileName($slice))), $bytes)
        $damagedTarget = Join-Path $fixture 'Corruption test'
        & rtk proxy $testSetup @silent "/DIR=$damagedTarget" ('/LOG=' + (Join-Path $fixture 'corrupt-bin.log'))
        Assert-Fixture ($LASTEXITCODE -ne 0 -and !(Test-Path -LiteralPath $uninstallKey) -and
            !(Test-Path -LiteralPath (Join-Path $damagedTarget 'version.ini'))) 'A same-size BIN with corrupted payload cannot complete installation.'
    } else {
        Assert-Fixture ($slices.Count -eq 0) 'The single-file installer has no external BIN.'
    }
    & rtk proxy $setup @silent "/DIR=$legacy" ('/LOG=' + (Join-Path $fixture 'legacy.log'))
    Assert-Fixture ($LASTEXITCODE -ne 0 -and !(Test-Path -LiteralPath (Join-Path $legacy 'ArtemisOS.exe'))) 'The installer blocks the ArtemisOS 1.x directory.'

    $desktop = Join-Path $portable 'fixture-desktop'
    $menu = Join-Path $portable 'fixture-menu'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($name in 'ArtemisOS.Multi.exe','ArtemisOS.Workspace.exe') {
        $sidecar = Join-Path $portable $name
        [IO.File]::Copy($adbFixture, $sidecar)
        $process = Start-ProcessFixture $sidecar
        & rtk proxy $setup @silent "/DIR=$portable" ('/LOG=' + (Join-Path $fixture "$name.log"))
        Assert-Fixture ($LASTEXITCODE -ne 0 -and !$process.HasExited -and !(Test-Path -LiteralPath $uninstallKey)) "Running $name blocks upgrade without being stopped."
        $process.Kill()
        [void]$process.WaitForExit(5000)
    }
    $hasher = [Security.Cryptography.SHA256]::Create()
    $instanceDir = (Join-Path $portable 'instances\04').ToUpperInvariant()
    try { $hash = [BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($instanceDir))).Replace('-','').ToLowerInvariant() }
    finally { $hasher.Dispose() }
    $lock = [Threading.Mutex]::new($true, "Local\ArtemisOS-Frontend-$hash")
    try {
        & rtk proxy $setup @silent "/DIR=$portable" ('/LOG=' + (Join-Path $fixture 'secondary-mutex.log'))
        Assert-Fixture ($LASTEXITCODE -ne 0 -and !(Test-Path -LiteralPath $uninstallKey)) 'The instance 04 mutex blocks upgrade before QEMU exists.'
    } finally { $lock.ReleaseMutex(); $lock.Dispose() }
    foreach ($base in $desktop,$menu) {
        [void][IO.Directory]::CreateDirectory($base)
        $link = $shell.CreateShortcut((Join-Path $base "$id 多开管理器.lnk"))
        $link.TargetPath = Join-Path $portable 'ArtemisOS.exe'
        $link.Arguments = '--manager'
        $link.Save()
    }
    foreach ($name in 'ArtemisOS 17 多开管理器','ArtemisOS 17 多开工作台') {
        $link = $shell.CreateShortcut((Join-Path $desktop "$name.lnk"))
        $link.TargetPath = Join-Path $portable $(if ($name.EndsWith('工作台')) {'ArtemisOS.Workspace.exe'} else {'ArtemisOS.Multi.exe'})
        $link.Arguments = '--manager'
        $link.Save()
    }
    & rtk proxy $setup @silent "/DIR=$portable" ('/LOG=' + (Join-Path $fixture 'portable.log'))
    Assert-Fixture ($LASTEXITCODE -eq 0) 'The installer can register and upgrade an extracted 2.2.1 installation.'
    $registration = Get-ItemProperty -LiteralPath $uninstallKey -Name DisplayVersion,InstallLocation
    Assert-Fixture ($registration.DisplayVersion -eq '2.4.2' -and $registration.InstallLocation.TrimEnd('\') -eq $portable) 'The 2.4.2 registration points to the upgraded portable directory.'
    Assert-Fixture ([IO.File]::ReadAllText("$portable\preview\engine\emulator.exe") -eq 'embedded 17269585' -and
        [IO.File]::ReadAllText("$portable\preview\emulator\emulator.exe") -eq 'fixture payload') 'Embedded and standalone launchers installed separately.'
    foreach ($previous in (Join-Path $desktop "$id 多开管理器.lnk"), (Join-Path $menu "$id 多开管理器.lnk"), (Join-Path $desktop 'ArtemisOS 17 多开管理器.lnk')) {
        Assert-Fixture (![IO.File]::Exists($previous)) "The previous launcher is retired at $previous."
    }

    $links = @((Join-Path $desktop "$id.lnk"), (Join-Path $menu "$id.lnk"), (Join-Path $menu "$id 设置.lnk"),
        (Join-Path $desktop 'ArtemisOS 17 多开工作台.lnk'), (Join-Path $menu 'ArtemisOS 17 多开工作台.lnk'))
    for ($i = 0; $i -lt $links.Count; $i++) {
        $path = $links[$i]
        $expectedArguments = if ($i -eq 2) { '--configure' } elseif ($i -ge 3) { '--manager' } else { '' }
        Assert-Fixture ([IO.File]::Exists($path)) "The installer creates $path."
        $link = $shell.CreateShortcut($path)
        Assert-Fixture ($link.TargetPath -eq (Join-Path $portable 'ArtemisOS.exe') -and $link.Arguments -eq $expectedArguments -and $link.WorkingDirectory -eq $portable) 'The shortcut opens the native launcher with the expected arguments and working directory.'
    }
    Assert-Fixture ([IO.File]::ReadAllText("$portable\update\server.txt") -eq 'fixture payload') 'The installer replaces a retired channel with the bundled OTA server.'
    Assert-Fixture ([IO.File]::ReadAllText("$portable\update\frontend\workspace-update.ps1") -eq 'fixture payload') 'The workspace updater is installed.'
    $updateShortcut = Join-Path $menu "$id 检查更新.lnk"
    Assert-Fixture ([IO.File]::Exists($updateShortcut)) 'The installer adds the Windows updater to the Start menu.'
    $link = $shell.CreateShortcut($updateShortcut)
    Assert-Fixture ($link.TargetPath -eq (Join-Path $portable 'update\Check-Update.cmd') -and $link.WorkingDirectory -eq (Join-Path $portable 'update')) 'The update shortcut uses this installation and its bundled updater.'

    $excluded = @("$image\.artemis-preview-payload", 'preview\emulator\.artemis-preview-payload',
        'payload\api37-google-apis.zip', 'Start-Preview.vbs')
    foreach ($name in $excluded) {
        Assert-Fixture (!(Test-Path -LiteralPath (Join-Path $portable $name))) "The setup excludes $name."
    }

    & rtk proxy $setup @silent "/DIR=$other" ('/LOG=' + (Join-Path $fixture 'relocation.log'))
    Assert-Fixture ($LASTEXITCODE -ne 0 -and !(Test-Path -LiteralPath (Join-Path $other 'ArtemisOS.exe'))) 'An existing registration blocks installation to a second directory.'

    $foreignProcess = Start-ProcessFixture $foreignAdb 5043
    $installedAdb = Join-Path $portable $adbRelative
    $defaultProcess = Start-ProcessFixture $installedAdb 5037
    & rtk proxy $setup @silent ('/LOG=' + (Join-Path $fixture 'adb-default.log'))
    Assert-Fixture ($LASTEXITCODE -ne 0 -and !$defaultProcess.HasExited -and !$foreignProcess.HasExited) 'Setup blocks the same-root default ADB and leaves both unowned processes alone.'
    $defaultProcess.Kill()
    [void]$defaultProcess.WaitForExit(5000)

    $otherShortcut = Join-Path $desktop 'ArtemisOS 17 多开管理器.lnk'
    $link = $shell.CreateShortcut($otherShortcut)
    $link.TargetPath = $foreignAdb
    $link.Arguments = '--manager'
    $link.Save()
    [IO.File]::WriteAllLines((Join-Path $portable 'version.ini'), @('[ArtemisOS-20-Preview]', 'Version=2.3.4'))
    Write-FixtureFiles $portable @('update\frontend\runtime\scrcpy-server','update\frontend\runtime\scrcpy.exe',"$image\system.img") 'previous release'
    $ownProcess = Start-ProcessFixture $installedAdb 5043
    & rtk proxy $setup @silent ('/LOG=' + (Join-Path $fixture 'reinstall.log'))
    Assert-Fixture ($LASTEXITCODE -eq 0) 'Reinstalling without /DIR uses the existing per-user installation.'
    Assert-Fixture ((Get-Content -LiteralPath (Join-Path $portable 'version.ini')) -contains 'Version=2.4.2') 'The registered 2.3.4 directory receives the upgrade.'
    foreach ($component in 'update\frontend\runtime\scrcpy-server','update\frontend\runtime\scrcpy.exe',"$image\system.img") {
        Assert-Fixture ([IO.File]::ReadAllText((Join-Path $portable $component)) -eq 'fixture payload') "Updated $component in place."
    }
    Assert-Fixture ([IO.File]::Exists($otherShortcut)) 'An identically named shortcut targeting another installation is preserved.'
    Assert-Fixture ($ownProcess.HasExited -and !$foreignProcess.HasExited) 'Reinstall stops only the dedicated ADB server for the selected installation.'
    foreach ($previous in '2.4.0','2.4.1') {
        [IO.File]::WriteAllLines((Join-Path $portable 'version.ini'), @('[ArtemisOS-20-Preview]', ("Version=" + $previous)))
        Set-ItemProperty -LiteralPath $uninstallKey -Name DisplayVersion -Value $previous
        Write-FixtureFiles $portable @('ArtemisOS.exe') 'previous frontend'
        & rtk proxy $setup @silent ('/LOG=' + (Join-Path $fixture ("upgrade-" + $previous + ".log")))
        Assert-Fixture ($LASTEXITCODE -eq 0 -and
            (Get-ItemPropertyValue -LiteralPath $uninstallKey -Name DisplayVersion) -eq '2.4.2' -and
            (Get-Content -LiteralPath "$portable\version.ini") -contains 'Version=2.4.2' -and
            (Get-FileHash "$portable\ArtemisOS.exe").Hash -eq (Get-FileHash "$app\ArtemisOS.exe").Hash) "$previous upgrades in place to 2.4.2 with the replacement frontend."
    }
    foreach ($name in $retained) {
        Assert-Fixture ([IO.File]::ReadAllText((Join-Path $portable $name)) -eq 'user sentinel') "The installer preserves $name."
    }

    $ownProcess = Start-ProcessFixture $installedAdb 5043
    & rtk proxy $uninstaller @silent ('/LOG=' + (Join-Path $fixture 'uninstall.log'))
    Assert-Fixture ($LASTEXITCODE -eq 0 -and !(Test-Path -LiteralPath $uninstallKey)) 'Uninstall removes the isolated 2.4.2 registration.'
    Assert-Fixture ($ownProcess.HasExited -and !$foreignProcess.HasExited) 'Uninstall stops only the dedicated ADB server for the selected installation.'
    foreach ($name in $retained) {
        Assert-Fixture ([IO.File]::ReadAllText((Join-Path $portable $name)) -eq 'user sentinel') "Uninstall retains $name."
    }
} finally {
    for ($i = $testProcesses.Count - 1; $i -ge 0; $i--) {
        $process = $testProcesses[$i]
        if (!$process.HasExited) { $process.Kill(); [void]$process.WaitForExit(5000) }
        $process.Dispose()
    }
    if ([IO.File]::Exists($uninstaller)) { & rtk proxy $uninstaller @silent | Out-Null }
}
