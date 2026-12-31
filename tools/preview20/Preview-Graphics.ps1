function Get-ArtemisPreviewGraphicsOptions {
    # Emulator 37.1.10 with Android 17 routes guest GLES and Vulkan through host Vulkan.
    [pscustomobject]@{ Key = 'auto'; Text = '自动选择（优先硬件 Vulkan）'; GpuMode = ''; Vendor = '' }
    [pscustomobject]@{ Key = 'vulkan'; Text = '硬件 Vulkan'; GpuMode = 'host'; Vendor = '' }
    [pscustomobject]@{ Key = 'vulkan_intel'; Text = 'Intel 显卡 Vulkan'; GpuMode = 'host'; Vendor = '8086' }
    [pscustomobject]@{ Key = 'vulkan_amd'; Text = 'AMD 显卡 Vulkan'; GpuMode = 'host'; Vendor = '1002' }
    [pscustomobject]@{ Key = 'lavapipe'; Text = '软件 Lavapipe（CPU 渲染）'; GpuMode = 'lavapipe'; Vendor = '' }
}

function Resolve-ArtemisPreviewGraphics([string]$Preference) {
    $option = Get-ArtemisPreviewGraphicsOptions | Where-Object Key -EQ $Preference
    if ($option) { return [pscustomobject]@{ Key = $option.Key; Warning = '' } }

    switch ($Preference) {
        'hardware' { return [pscustomobject]@{ Key = 'vulkan'; Warning = '' } }
        'software' { return [pscustomobject]@{ Key = 'lavapipe'; Warning = '' } }
        'host' {
            return [pscustomobject]@{ Key = 'vulkan'; Warning = '2.0 预览版将旧版硬件 OpenGL 设置映射为硬件 Vulkan。' }
        }
        { $_ -in @('swiftshader', 'swangle') } {
            return [pscustomobject]@{ Key = 'lavapipe'; Warning = '2.0 预览版将旧版 SwiftShader 设置映射为软件 Lavapipe。' }
        }
        default { return [pscustomobject]@{ Key = 'auto'; Warning = '' } }
    }
}

function Get-ArtemisPreviewGraphicsCandidates([string]$Graphics, [string]$GraphicsDevice = '', [object[]]$VideoControllers) {
    $keys = if ($Graphics -eq 'auto') { 'vulkan', 'lavapipe' } else { $Graphics }
    $options = @(Get-ArtemisPreviewGraphicsOptions)
    foreach ($key in $keys) {
        $option = $options | Where-Object Key -EQ $key
        if (!$option) { throw "无效的 2.0 预览版图形渲染模式：$key" }

        $device = ''
        if ($option.Vendor) {
            $selection = @{ Renderer = $option.Key; DeviceId = $GraphicsDevice }
            if ($PSBoundParameters.ContainsKey('VideoControllers')) { $selection.VideoControllers = $VideoControllers }
            $device = Get-ArtemisSelectedVulkanDevice @selection
        }

        [pscustomobject]@{
            Key = $option.Key
            Text = $option.Text
            GpuMode = $option.GpuMode
            ExpectedAdapter = $device
            ExpectedVendor = $option.Vendor
            Environment = @{ ANDROID_EMU_VK_SELECT_GPU = $(if ($device) { $device } else { $null }) }
        }
    }
}

function Get-ArtemisPreviewActiveGraphics($Candidate, [string[]]$LogPaths) {
    $report = @{}
    $pattern = '\|\s+Graphics (?<field>Adapter Vendor|API Version|Adapter(?! (?:Vendor|Id)(?:\s|$)))\s+(?<value>.+)$'
    foreach ($match in (Select-String -LiteralPath $LogPaths -Pattern $pattern)) {
        $report[$match.Matches[0].Groups['field'].Value] = $match
    }
    if (!$report['Adapter'] -or !$report['API Version'] -or ($Candidate.ExpectedVendor -and !$report['Adapter Vendor'])) { return }

    $adapter = $report['Adapter'].Matches[0].Groups['value'].Value.Trim()
    $api = $report['API Version'].Matches[0].Groups['value'].Value
    if ($api -notmatch '^Vulkan\s') { throw "2.0 预览版图形初始化报告了非 Vulkan API：$api" }
    if ($Candidate.GpuMode -eq 'lavapipe') {
        if ($adapter -notmatch '\b(?:llvmpipe|lavapipe)\b') { throw "Lavapipe 未生效。当前渲染设备为 $adapter。" }
    } elseif ($adapter -match 'SwiftShader|Subzero|llvmpipe|lavapipe|Microsoft Basic Render|\bCPU\b|software') {
        throw "硬件 Vulkan 未生效。当前渲染设备为 $adapter。"
    }

    if ($Candidate.ExpectedVendor) {
        $vendor = $report['Adapter Vendor'].Matches[0].Groups['value'].Value
        if ($vendor -notmatch ('\(Vendor 0x' + $Candidate.ExpectedVendor + '\)\s*$') -or $adapter -ine $Candidate.ExpectedAdapter) {
            throw "指定显卡 Vulkan 未生效。已选 $($Candidate.ExpectedAdapter)，当前渲染设备为 $adapter（$vendor）。"
        }
    }
    return $report['Adapter']
}
