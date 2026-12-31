param(
    [Parameter(Mandatory = $true)][string]$Serial,
    [Parameter(Mandatory = $true)][int]$EmulatorPid,
    [ValidateSet('auto','swiftshader')][string]$Graphics = 'auto',
    [ValidateSet('ArtemisOS-15','ArtemisOS-20-Preview')][string]$Product = 'ArtemisOS-15',
    [long]$EngineTicks,
    [int]$FrontendPid,
    [long]$FrontendTicks,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Handoff
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'core.ps1')
$dataRoot = Join-Path $root 'data\update'
Assert-UpdatePathSafe $dataRoot
[void][IO.Directory]::CreateDirectory($dataRoot)
$log = Join-Path $dataRoot 'bridge.log'
Assert-UpdatePathSafe $log
function Write-BridgeLog([string]$Message) {
    Assert-UpdatePathSafe $log
    Add-Content -LiteralPath $log -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $Message" -Encoding UTF8
}
function Send-BridgeResponse($Stream, [int]$Code, $Body) {
    $json = $Body | ConvertTo-Json -Compress -Depth 8
    $bodyBytes = [Text.Encoding]::UTF8.GetBytes($json)
    $status = if ($Code -eq 200) { 'OK' } elseif ($Code -eq 403) { 'Forbidden' } else { 'Bad Request' }
    $headers = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $Code $status`r`nContent-Type: application/json; charset=utf-8`r`nContent-Length: $($bodyBytes.Length)`r`nCache-Control: no-store`r`nConnection: close`r`n`r`n")
    $Stream.Write($headers, 0, $headers.Length)
    $Stream.Write($bodyBytes, 0, $bodyBytes.Length)
    $Stream.Flush()
}
if ($Serial -notmatch '^emulator-\d+$' -or $EmulatorPid -le 0) { throw '模拟器参数无效。' }
$isPreview = $Product -eq 'ArtemisOS-20-Preview'
$adbArguments = @()
$ownedEngine = Get-Process -Id $EmulatorPid -ErrorAction Stop
[void]$ownedEngine.Handle
$ownedFrontend = $null
$device = $Serial
if ($isPreview) {
    if ($FrontendPid -le 0 -or -not $Handoff) { throw 'Android 17 更新交接参数无效。' }
    $consolePort = Get-PreviewUpdateConsolePort $Serial
    $devicePort = $consolePort + 1
    $ownedFrontend = Get-Process -Id $FrontendPid -ErrorAction Stop
    [void]$ownedFrontend.Handle
    $validEngines = @('preview\emulator\bin\qemu-system-x86_64.exe',
        'preview\engine\bin\qemu-system-x86_64.exe',
        'preview\emulator\qemu\windows-x86_64\qemu-system-x86_64.exe',
        'preview\emulator\qemu\windows-x86_64\qemu-system-x86_64-headless.exe') | ForEach-Object { Join-Path $root $_ }
    if ($ownedEngine.StartTime.ToUniversalTime().Ticks -ne $EngineTicks -or $ownedEngine.Path -notin $validEngines -or
        $ownedFrontend.StartTime.ToUniversalTime().Ticks -ne $FrontendTicks -or $ownedFrontend.Path -ine (Join-Path $root 'ArtemisOS.exe')) {
        throw '无法确认 Android 17 更新请求属于此安装。'
    }
    $engineCommand = (Get-CimInstance Win32_Process -Filter "ProcessId=$EmulatorPid" -ErrorAction Stop).CommandLine
    $portPattern = if ($ownedEngine.Path -in $validEngines[0,1]) {
        '(?:\s|")avdstart,serial_number=' + $consolePort + ',adb_port=' + $devicePort + ','
    } else {
        '(?:^|\s|")(?:-port"?\s+"?' + $consolePort + '|(?:-ports|-android-ports)"?\s+"?' + $consolePort + ',' + $devicePort + ')"?(?:\s|$)'
    }
    if ($engineCommand -cnotmatch $portPattern) { throw '无法确认 Android 17 更新端口属于当前模拟器。' }
    $adbArguments = @('-P', '5043')
    $device = "127.0.0.1:$devicePort"
}
# Both products ship the same signed APK. Keep the identifier first shipped on Android 17.
$updatePackage = 'cn.artemisos.updater.android17'
$adb = Join-Path $root 'sdk\platform-tools\adb.exe'
$apk = Join-Path $PSScriptRoot 'ArtemisUpdate.apk'
Assert-UpdatePathSafe $adb
Assert-UpdatePathSafe $apk
if (-not (Test-Path -LiteralPath $apk -PathType Leaf)) { throw '更新应用不存在。' }
function Invoke-BridgeAdb([string[]]$Arguments) {
    $old = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = & $adb @adbArguments @Arguments 2>&1
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $old }
    return [pscustomobject]@{Code=$code;Output=(($output | ForEach-Object { "$_" }) -join "`n").Trim()}
}
function Get-BridgeInstalledApkHash([string]$Package) {
    $path = Invoke-BridgeAdb @('-s', $device, 'shell', 'pm', 'path', '--user', '0', $Package)
    if ($path.Code -ne 0 -or $path.Output -notmatch '\Apackage:(/data/app/[A-Za-z0-9_.~=/+-]+/base\.apk)\z') { return $null }
    $installedApk = $Matches[1]
    $hash = Invoke-BridgeAdb @('-s', $device, 'shell', 'sha256sum', $installedApk)
    if ($hash.Code -ne 0 -or $hash.Output -notmatch '\A([a-fA-F0-9]{64})\s+') { return $null }
    return $Matches[1]
}
function Test-BridgeInstalledApk {
    return (Get-BridgeInstalledApkHash $updatePackage) -ieq (Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash
}
$bytes = New-Object byte[] 32
$random = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $random.GetBytes($bytes) } finally { $random.Dispose() }
$token = ([BitConverter]::ToString($bytes)).Replace('-', '').ToLowerInvariant()
$listener = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = ([Net.IPEndPoint]$listener.LocalEndpoint).Port
$reversePort = $null
try {
    $deadline = [DateTime]::UtcNow.AddMinutes(5)
    $ready = $false
    while ([DateTime]::UtcNow -lt $deadline -and !$ownedEngine.HasExited -and (!$ownedFrontend -or !$ownedFrontend.HasExited)) {
        $boot = Invoke-BridgeAdb @('-s', $device, 'shell', 'getprop', 'sys.boot_completed')
        if ($boot.Code -eq 0 -and $boot.Output -eq '1') { $ready = $true; break }
        Start-Sleep -Seconds 2
    }
    if (-not $ready) { throw '等待模拟器启动超时。' }
    if (-not (Test-BridgeInstalledApk)) {
        $installed = Invoke-BridgeAdb @('-s', $device, 'install', '-r', $apk)
        if ($installed.Code -ne 0 -or $installed.Output -notmatch 'Success' -or !(Test-BridgeInstalledApk)) { throw '无法安装并校验安卓更新入口。' }
    }
    $forward = Invoke-BridgeAdb @('-s', $device, 'reverse', '--no-rebind', 'tcp:0', "tcp:$port")
    $guestPort = 0
    if ($forward.Code -ne 0 -or ![int]::TryParse($forward.Output, [ref]$guestPort) -or
        $guestPort -lt 1024 -or $guestPort -gt 65535) { throw '无法建立 Android 本地更新连接。' }
    $reversePort = "tcp:$guestPort"
    $component = "$updatePackage/cn.artemisos.updater.BootstrapReceiver"
    $broadcast = Invoke-BridgeAdb @('-s', $device, 'shell', 'am', 'broadcast', '-n', $component, '--es', 'token', $token, '--ei', 'port', [string]$guestPort)
    if ($broadcast.Code -ne 0 -or $broadcast.Output -match 'Permission Denial|Error') { throw '无法初始化安卓更新入口。' }
    if (!$isPreview -and (Get-BridgeInstalledApkHash 'cn.artemisos.updater') -ieq
            'CB1297B96EB3F55D4722688A5BD67BC8CD317397916C17F970A27348566CA38C') {
        $disabled = Invoke-BridgeAdb @('-s', $device, 'shell', 'pm', 'disable-user', '--user', '0', 'cn.artemisos.updater')
        if ($disabled.Code -ne 0) { Write-BridgeLog '旧更新入口仍可见。请从应用列表打开新版 ArtemisOS 更新。' }
    }
    Write-BridgeLog '更新入口已就绪。'
    while (!$ownedEngine.HasExited -and (!$ownedFrontend -or !$ownedFrontend.HasExited)) {
        if (-not $listener.Pending()) { Start-Sleep -Milliseconds 200; continue }
        $client = $listener.AcceptTcpClient()
        $client.ReceiveTimeout = 5000
        $client.SendTimeout = 5000
        $stream = $client.GetStream()
        $reader = New-Object IO.StreamReader($stream, [Text.Encoding]::ASCII, $false, 4096, $true)
        $staged = $null
        $applyRequested = $false
        try {
            $first = $reader.ReadLine()
            if (-not $first -or $first.Length -gt 2048 -or $first -notmatch '^(GET|POST) (/v1/(?:status|check|install)) HTTP/1\.[01]$') { throw '请求无效。' }
            $method = $matches[1]
            $route = $matches[2]
            $headers = @{}
            $headerSize = 0
            while ($null -ne ($line = $reader.ReadLine()) -and $line.Length -gt 0) {
                $headerSize += $line.Length
                if ($headerSize -gt 8192 -or $line.Length -gt 2048 -or $line -notmatch '^([^:]+):\s*(.*)$') { throw '请求标头无效。' }
                $headers[$matches[1].Trim().ToLowerInvariant()] = $matches[2].Trim()
            }
            if ($headers['x-artemis-token'] -cne $token) {
                Send-BridgeResponse $stream 403 @{ok=$false;message='更新请求未获授权。'}
                continue
            }
            if (($route -eq '/v1/status' -and $method -ne 'GET') -or
                ($route -ne '/v1/status' -and $method -ne 'POST')) { throw '请求方法无效。' }
            if ($route -eq '/v1/status') {
                $body = @{ok=$true;message=('当前版本：' + (Get-UpdateVersion $root))}
            } elseif ($route -eq '/v1/check') {
                $offer = Get-UpdateOffer $root -Product $Product
                if ($null -eq $offer) {
                    $body = @{ok=$true;available=$false;message=('当前版本：' + (Get-UpdateVersion $root) + '，暂无新版本。')}
                } else {
                    $total = [long]0
                    foreach ($entry in @($offer.Manifest.files)) { $total += [long]$entry.size }
                    $body = @{ok=$true;available=$true;version=$offer.Manifest.to;notes=$offer.Manifest.notes;size=$total}
                }
            } else {
                $offer = Get-UpdateOffer $root -Product $Product
                if ($null -eq $offer) { throw '当前暂无可用更新。' }
                $staged = Stage-UpdateOffer $root $offer -Product $Product
                $body = @{ok=$true;message='更新已验证，正在关闭模拟器并安装，完成后会自动启动。'}
            }
            Send-BridgeResponse $stream 200 $body
            if ($staged) { $applyRequested = $true }
        } catch {
            $message = $_.Exception.Message
            try { Send-BridgeResponse $stream 400 @{ok=$false;message=$message} } catch { }
            Write-BridgeLog "请求处理失败：$message"
        } finally {
            $reader.Dispose()
            $stream.Dispose()
            $client.Dispose()
        }
        if ($applyRequested) {
            $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            $apply = Join-Path $PSScriptRoot 'apply.ps1'
            $args = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-WindowStyle','Hidden',
                '-File',('"' + $apply + '"'),'-Staging',('"' + $staged + '"'),'-Serial',$Serial,
                '-Graphics',$Graphics,'-Product',$Product)
            if ($isPreview) { $args += @('-PreviewHandoff',$Handoff,'-FrontendPid',[string]$FrontendPid,'-FrontendTicks',[string]$FrontendTicks) }
            else { $args += @('-EmulatorPid',[string]$EmulatorPid) }
            Start-Process -FilePath $powershell -ArgumentList $args -WindowStyle Hidden | Out-Null
            break
        }
    }
} catch { Write-BridgeLog $_.Exception.Message; exit 1 }
finally {
    $listener.Stop()
    if ($reversePort -and !$ownedEngine.HasExited) {
        $null = Invoke-BridgeAdb @('-s', $device, 'reverse', '--remove', $reversePort)
    }
    $ownedEngine.Dispose()
    if ($ownedFrontend) { $ownedFrontend.Dispose() }
}
