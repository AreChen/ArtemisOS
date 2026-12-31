. (Join-Path $PSScriptRoot 'settings.ps1')
. (Join-Path $PSScriptRoot 'Preview-Graphics.ps1')

$script:ArtemisPreviewProfiles = [ordered]@{
    low = '低：2 核 / 4 GB；建议电脑内存至少 8 GB'
    medium = '中：4 核 / 4 GB；建议电脑内存至少 16 GB'
    high = '高：6 核 / 8 GB；建议电脑内存至少 16 GB'
}

$script:ArtemisPreviewDisplays = [ordered]@{
    '720x1280' = '720 × 1280（竖屏 9:16，省资源）'
    '1080x1920' = '1080 × 1920（竖屏 9:16，较清晰）'
    '1280x720' = '1280 × 720（横屏 16:9，省资源）'
    '1920x1080' = '1920 × 1080（横屏 16:9，较清晰）'
    '720p' = '720 × 1600（默认，竖屏 9:20）'
    '900p' = '900 × 2000（竖屏 9:20）'
    '1080p' = '1080 × 2400（竖屏 9:20）'
}

$script:ArtemisPreviewCarriers = [ordered]@{
    mobile = '中国移动（LTE）'
    telecom = '中国电信（LTE）'
    unicom = '中国联通（LTE）'
}

$script:ArtemisPreviewFrontends = [ordered]@{
    artemis = 'ArtemisOS 自定义窗口（默认）'
    native = 'Android Emulator 原生窗口'
}

function Get-ArtemisPreviewResources([string]$Profile) {
    # The Android 17 phone AVD launcher enforces 4096 MiB minimum.
    if ($Profile -eq 'low') { return [pscustomobject]@{ Cpu = 2; MemoryMB = 4096 } }
    return Get-ArtemisResources $Profile
}

function Get-ArtemisPreviewDisplay([string]$Resolution) {
    return Get-ArtemisDisplay $Resolution
}

function Test-ArtemisPreviewDisplayFps([string]$Value) {
    return Test-ArtemisMaxFps $Value
}

function Get-ArtemisPreviewPreferenceFields {
    return [ordered]@{
        Profile = @{ Key = 'profile'; Default = 'low'; Options = $script:ArtemisPreviewProfiles.Keys }
        Cleanup = @{ Key = 'cleanup'; Default = '1'; Options = @('0', '1') }
        VideoCompat = @{ Key = 'video_compat'; Default = '1'; Options = @('0', '1') }
        Carrier = @{ Key = 'carrier'; Default = 'mobile'; Options = $script:ArtemisPreviewCarriers.Keys }
        Graphics = @{ Key = 'graphics'; Default = 'auto'; Options = @((Get-ArtemisPreviewGraphicsOptions).Key) }
        GraphicsDevice = @{ Key = 'graphics_device'; Default = '' }
        Resolution = @{ Key = 'resolution'; Default = '720p'; Options = $script:ArtemisPreviewDisplays.Keys }
        Frontend = @{ Key = 'frontend'; Default = 'artemis'; Options = $script:ArtemisPreviewFrontends.Keys }
        DisplayFps = @{ Key = 'max_fps'; Default = 60 }
    }
}

function Read-ArtemisPreviewPreferenceValues([string]$Path) {
    $values = @{}
    try {
        # Allow an atomic replacement while a launch still reads the previous settings.
        $stream = [IO.File]::Open($Path, 'Open', 'Read', [IO.FileShare]::Read -bor [IO.FileShare]::Delete)
    } catch [IO.FileNotFoundException] {
        return $values
    } catch [IO.DirectoryNotFoundException] {
        return $values
    }
    $reader = [IO.StreamReader]::new($stream)
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            if ($line -match '^([a-z_][a-z0-9_.-]*)=(.*)$') { $values[$matches[1]] = $matches[2] }
        }
    } finally { $reader.Dispose() }
    return $values
}

function ConvertTo-ArtemisPreviewPreferences([hashtable]$Values, $Fields) {
    $settings = [ordered]@{}
    foreach ($name in $Fields.Keys) {
        $field = $Fields[$name]
        $value = [string]$Values[$field.Key]
        switch ($name) {
            'Graphics' {
                if (!$value) { $value = $field.Default }
                $resolved = Resolve-ArtemisPreviewGraphics -Preference $value
                $settings[$name] = $resolved.Key
                $settings['GraphicsWarning'] = $resolved.Warning
            }
            'GraphicsDevice' {
                $settings[$name] = if ($settings.Graphics -in @('vulkan_intel', 'vulkan_amd') -and (Test-ArtemisGraphicsDeviceId $value)) { $value } else { $field.Default }
            }
            'DisplayFps' {
                $settings[$name] = if (Test-ArtemisPreviewDisplayFps $value) { [int]$value } else { $field.Default }
            }
            default {
                $settings[$name] = if ($value -in $field.Options) { $value.ToLowerInvariant() } else { $field.Default }
            }
        }
    }
    return [pscustomobject]$settings
}

function Get-ArtemisPreviewPreferences([string]$Root) {
    $path = Join-Path $Root 'data\preferences.ini'
    return ConvertTo-ArtemisPreviewPreferences (Read-ArtemisPreviewPreferenceValues $path) (Get-ArtemisPreviewPreferenceFields)
}

function Write-ArtemisPreviewPreferences([string]$Root, [hashtable]$Changes) {
    $fields = Get-ArtemisPreviewPreferenceFields
    foreach ($name in $Changes.Keys) {
        $value = [string]$Changes[$name]
        if ($name -eq 'DisplayFps') {
            if (!(Test-ArtemisPreviewDisplayFps $value)) { throw '帧率上限必须是 1–240 之间的整数。' }
        } elseif ($name -eq 'GraphicsDevice') {
            if ($value -and !(Test-ArtemisGraphicsDeviceId $value)) { throw '无效的渲染设备标识。' }
        } elseif (!$fields.Contains($name) -or $value -notin $fields[$name].Options) {
            throw "无效的模拟器配置（$name）。"
        }
    }

    $path = [IO.Path]::GetFullPath((Join-Path $Root 'data\preferences.ini'))
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $identity = $hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($path.ToLowerInvariant()))
        $lockName = 'Local\ArtemisOS-Preview-Settings-' + [BitConverter]::ToString($identity).Replace('-', '')
    } finally { $hash.Dispose() }
    $mutex = [Threading.Mutex]::new($false, $lockName)
    $ownsLock = $false
    $temp = $path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        try { $ownsLock = $mutex.WaitOne(10000) } catch [Threading.AbandonedMutexException] { $ownsLock = $true }
        if (!$ownsLock) { throw '配置正在保存，请稍后重试。' }

        $values = Read-ArtemisPreviewPreferenceValues $path
        $settings = ConvertTo-ArtemisPreviewPreferences $values $fields
        $graphics = if ($Changes.ContainsKey('Graphics')) { $Changes.Graphics } else { $settings.Graphics }
        $graphicsDevice = if ($Changes.ContainsKey('GraphicsDevice')) { $Changes.GraphicsDevice }
            elseif ($graphics -eq $settings.Graphics) { $settings.GraphicsDevice }
            else { '' }
        if ($graphicsDevice -and $graphics -notin @('vulkan_intel', 'vulkan_amd')) {
            throw '只有 Intel 和 AMD Vulkan 模式支持指定渲染设备。'
        }
        $settings.GraphicsDevice = $graphicsDevice
        $keys = @(
            foreach ($name in $fields.Keys) {
                $key = $fields[$name].Key
                $values[$key] = if ($name -eq 'GraphicsDevice') { [string]$settings.GraphicsDevice }
                    elseif ($Changes.ContainsKey($name)) { ([string]$Changes[$name]).ToLowerInvariant() }
                    else { [string]$settings.$name }
                $key
            }
        )
        $keys += @($values.Keys | Where-Object { $_ -notin $keys } | Sort-Object)
        $lines = @($keys | ForEach-Object { "$_=$($values[$_])" })
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        [IO.File]::WriteAllText($temp, (($lines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($path)) { [IO.File]::Replace($temp, $path, [NullString]::Value) }
        else { [IO.File]::Move($temp, $path) }
    } finally {
        try {
            if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
        } finally {
            if ($ownsLock) { $mutex.ReleaseMutex() }
            $mutex.Dispose()
        }
    }
}
