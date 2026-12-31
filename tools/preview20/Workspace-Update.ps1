param(
    [Parameter(Mandatory)][ValidateSet('Check','Stage','Apply')][string]$Mode,
    [ValidatePattern('^[0-9a-f]{64}$')][string]$Expected,
    [ValidatePattern('^staged-[0-9a-f]{32}$')][string]$StageName,
    [int]$OwnerId, [long]$OwnerTicks
)
$ErrorActionPreference = 'Stop'
$update = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent $update
$product = 'ArtemisOS-20-Preview'
$launcher = Join-Path $root 'ArtemisOS.exe'
$pending = Join-Path $root 'data\update\pending\applying.flag'
function Get-Digest([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','').ToLowerInvariant() }
    finally { $sha.Dispose() }
}
function Read-WorkspaceOffer {
    if (Test-Path -LiteralPath $pending) { throw '上次更新中断。请关闭全部实例及工作台，再运行安装目录中的 update\Check-Update.cmd 进行恢复。' }
    $offer = Get-UpdateOffer $root $product
    if ($Mode -eq 'Check') {
        if (!$offer) { return @{target=''} }
        [long]$bytes = 0
        $seen = @{}
        foreach ($file in $offer.Manifest.files) {
            if (!$seen[$file.sha256]) { $bytes += $file.size; $seen[$file.sha256] = $true }
        }
        return @{target=$offer.Manifest.to;notes=$offer.Manifest.notes;bytes=$bytes;digest=(Get-Digest $offer.Bytes)}
    }
    if (!$offer -or (Get-Digest $offer.Bytes) -cne $Expected) { throw '更新清单已变动，请重新检查后确认。' }
    $guard = [Threading.Mutex]::new($false,(Get-UpdateMutexName $root))
    $held = $false
    try {
        try { $held = $guard.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
        if (!$held) { throw '其他实例正在启动或更新，请稍后再试。' }
        $path = Stage-UpdateOffer $root $offer $product
        return @{stage=[IO.Path]::GetFileName($path)}
    } finally {
        if ($held) { $guard.ReleaseMutex() }
        $guard.Dispose()
    }
}
if ($Mode -ne 'Apply') {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    try {
        . (Join-Path $update 'core.ps1')
        $reply = Read-WorkspaceOffer
        [Console]::WriteLine(($reply | ConvertTo-Json -Compress))
    } catch {
        [Console]::WriteLine((@{error=$_.Exception.Message} | ConvertTo-Json -Compress))
        exit 1
    }
    return
}
Add-Type -AssemblyName System.Windows.Forms
$progress = $null
try {
    . (Join-Path $update 'core.ps1')
    if (!$Expected -or !$StageName -or $OwnerId -le 0 -or $OwnerTicks -le 0) { throw '缺少更新交接信息。' }
    $owner = Get-Process -Id $OwnerId -ErrorAction SilentlyContinue
    if ($owner) {
        try {
            if (!$owner.HasExited -and ($owner.StartTime.ToUniversalTime().Ticks -ne $OwnerTicks -or $owner.Path -ine $launcher)) {
                throw '工作台进程已变化，取消安装。'
            }
            if (!$owner.WaitForExit(60000)) { throw '工作台未完成关闭，取消安装。' }
        } finally { $owner.Dispose() }
    }
    $path = Join-Path (Join-Path $root 'data\update') $StageName
    $json = Join-Path $path 'manifest.json'
    Assert-UpdatePathSafe $json
    $bytes = [IO.File]::ReadAllBytes($json)
    if ((Get-Digest $bytes) -cne $Expected) { throw '暂存清单已变化，取消安装。' }
    $version = ([Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json).to
    $apply = Join-Path $update 'apply.ps1'
    Assert-UpdatePathSafe $apply
    [Windows.Forms.Application]::EnableVisualStyles()
    $progress = [Windows.Forms.Form]::new()
    $progress.Text = '正在安装 ArtemisOS 17 更新，请稍候…'
    $progress.ControlBox = $false
    $progress.StartPosition = 'CenterScreen'
    $progress.FormBorderStyle = 'FixedDialog'
    $progress.Width = 420
    $progress.Height = 82
    $bar = [Windows.Forms.ProgressBar]::new()
    $bar.Dock = 'Fill'
    $bar.Style = 'Marquee'
    $progress.Controls.Add($bar)
    $progress.Show()
    # The worker validates the signed manifest, all objects and current files again under the install lock.
    $argsList = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$apply+'"'),
        '-Staging',('"'+$path+'"'),'-ExpectedManifest',$Expected,'-Product',$product,'-Serial','emulator-5584','-RequireClosed','-NoRestart')
    $worker = Start-Process -FilePath "$PSHOME\powershell.exe" -WindowStyle Hidden -ArgumentList $argsList -PassThru
    try {
        while (!$worker.WaitForExit(100)) { [Windows.Forms.Application]::DoEvents() }
        if ($worker.ExitCode -ne 0 -or (Get-UpdateVersion $root) -cne $version) {
            throw '安装未完成。请确认所有实例均已退出，详见安装目录下的 data\update\update.log。'
        }
    } finally { $worker.Dispose() }
} catch {
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message,'ArtemisOS 17 更新','OK','Warning')
} finally {
    if ($progress) { $progress.Dispose() }
}
if (!(Test-Path -LiteralPath $pending) -and (Test-Path -LiteralPath $launcher -PathType Leaf)) {
    Start-Process -FilePath $launcher -ArgumentList '--manager' -WorkingDirectory $root
}
