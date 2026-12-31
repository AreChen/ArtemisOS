[CmdletBinding()]
param(
    [string]$SetProfile,
    [string]$SetCleanup,
    [string]$SetVideoCompat,
    [string]$SetCarrier,
    [string]$SetGraphics,
    [AllowEmptyString()][string]$SetGraphicsDevice,
    [string]$SetResolution,
    [string]$SetFrontend,
    [Alias('SetDisplayFps')][string]$SetMaxFps,
    [switch]$NoGui
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Preview-Settings.ps1')
$root = $PSScriptRoot

if ($NoGui) {
    $changes = @{}
    foreach ($name in (Get-ArtemisPreviewPreferenceFields).Keys) {
        $parameter = if ($name -eq 'DisplayFps') { 'SetMaxFps' } else { "Set$name" }
        if ($PSBoundParameters.ContainsKey($parameter)) { $changes[$name] = $PSBoundParameters[$parameter] }
    }
    Write-ArtemisPreviewPreferences $root $changes
    return
}

$preferences = Get-ArtemisPreviewPreferences $root
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()

$title = 'ArtemisOS 2.0 Preview'
$form = New-Object Windows.Forms.Form
$form.Text = "$title - 配置"
$form.ClientSize = New-Object Drawing.Size(620, 657)
$form.AutoScroll = $true
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.MinimizeBox = $false
$form.Font = New-Object Drawing.Font('Microsoft YaHei UI', 9.5)
$iconPath = Join-Path $root 'ArtemisOS15.ico'
if (Test-Path -LiteralPath $iconPath -PathType Leaf) { $form.Icon = New-Object Drawing.Icon($iconPath) }

$heading = New-Object Windows.Forms.Label
$heading.Location = New-Object Drawing.Point(20, 16)
$heading.Size = New-Object Drawing.Size(580, 28)
$heading.Text = '选择模拟器配置'
$heading.Font = New-Object Drawing.Font('Microsoft YaHei UI', 12, [Drawing.FontStyle]::Bold)
$form.Controls.Add($heading)

$group = New-Object Windows.Forms.GroupBox
$group.Location = New-Object Drawing.Point(20, 48)
$group.Size = New-Object Drawing.Size(580, 155)
$group.Text = '虚拟 CPU 和内存'
$form.Controls.Add($group)

$buttons = @{}
$radioY = 28
foreach ($key in $script:ArtemisPreviewProfiles.Keys) {
    $radio = New-Object Windows.Forms.RadioButton
    $radio.Location = New-Object Drawing.Point(20, $radioY)
    $radio.Size = New-Object Drawing.Size(535, 28)
    $radio.Text = $script:ArtemisPreviewProfiles[$key]
    $radio.Checked = ($preferences.Profile -eq $key)
    $group.Controls.Add($radio)
    $buttons[$key] = $radio
    $radioY += 36
}

$cleanup = New-Object Windows.Forms.CheckBox
$cleanup.Location = New-Object Drawing.Point(23, 218)
$cleanup.Size = New-Object Drawing.Size(575, 28)
$cleanup.Text = '停用可选的 Google 预装应用（如镜像内存在）'
$cleanup.Checked = ($preferences.Cleanup -eq '1')
$form.Controls.Add($cleanup)

$videoCompat = New-Object Windows.Forms.CheckBox
$videoCompat.Location = New-Object Drawing.Point(23, 250)
$videoCompat.Size = New-Object Drawing.Size(575, 28)
$videoCompat.Text = '视频兼容模式（软件解码，改善部分摄像头播放；可能增加 CPU 占用）'
$videoCompat.Checked = ($preferences.VideoCompat -eq '1')
$form.Controls.Add($videoCompat)

function Get-ConfigChoices([Collections.IDictionary]$Labels) {
    foreach ($key in $Labels.Keys) {
        [pscustomobject]@{ Key = $key; Text = $Labels[$key] }
    }
}

function Set-ConfigChoices([Windows.Forms.ComboBox]$List, [object[]]$Choices, [string]$SelectedKey) {
    $List.Items.Clear()
    $List.Tag = $Choices
    foreach ($choice in $Choices) {
        $index = $List.Items.Add([string]$choice.Text)
        if ($choice.Key -eq $SelectedKey) { $List.SelectedIndex = $index }
    }
}

function Get-ConfigSelectedKey([Windows.Forms.ComboBox]$List) {
    if ($List.SelectedIndex -ge 0) { return $List.Tag[$List.SelectedIndex].Key }
}

function Add-ConfigChoice([string]$Label, [int]$Top, [int]$Width, [object[]]$Choices, [string]$SelectedKey) {
    $caption = New-Object Windows.Forms.Label
    $caption.Location = New-Object Drawing.Point(23, ($Top + 4))
    $caption.Size = New-Object Drawing.Size(115, 28)
    $caption.Text = $Label
    $form.Controls.Add($caption)

    $list = New-Object Windows.Forms.ComboBox
    $list.Location = New-Object Drawing.Point(140, $Top)
    $list.Size = New-Object Drawing.Size($Width, 28)
    $list.AccessibleName = $Label.TrimEnd('：')
    $list.DropDownStyle = 'DropDownList'
    Set-ConfigChoices $list $Choices $SelectedKey
    $form.Controls.Add($list)
    return $list
}

$carrier = Add-ConfigChoice '模拟运营商：' 286 210 @(Get-ConfigChoices $script:ArtemisPreviewCarriers) $preferences.Carrier
$graphics = Add-ConfigChoice '图形渲染：' 325 450 @(Get-ArtemisPreviewGraphicsOptions) $preferences.Graphics
$renderDevice = Add-ConfigChoice '渲染设备：' 364 450 @() ''
function Update-ConfigDevices {
    $mode = Get-ConfigSelectedKey $graphics
    $renderDevice.Enabled = ($mode -in @('vulkan_intel', 'vulkan_amd'))
    if (!$renderDevice.Enabled) {
        Set-ConfigChoices $renderDevice @([pscustomobject]@{ Key = ''; Text = '由当前渲染模式选择设备' }) ''
        return
    }

    $choices = @([pscustomobject]@{ Key = ''; Text = '自动选择（仅有一张对应厂商显卡时）' })
    try {
        $choices += @(Get-ArtemisVulkanDevices -Renderer $mode | ForEach-Object {
            [pscustomobject]@{ Key = $_.Id; Text = $_.Name }
        })
    } catch {
        $choices[0].Text = '无法读取显卡，请检查驱动或选择其他模式'
    }
    $selected = if ($mode -eq $preferences.Graphics) { $preferences.GraphicsDevice } else { '' }
    if ($selected -and $selected -notin $choices.Key) {
        $choices += [pscustomobject]@{ Key = $selected; Text = '已保存的显卡当前不可用，请重新选择' }
    }
    Set-ConfigChoices $renderDevice $choices $selected
}
$graphics.Add_SelectedIndexChanged({ Update-ConfigDevices })
Update-ConfigDevices

$resolution = Add-ConfigChoice '屏幕分辨率：' 403 450 @(Get-ConfigChoices $script:ArtemisPreviewDisplays) $preferences.Resolution
$frontend = Add-ConfigChoice '显示前端：' 442 450 @(Get-ConfigChoices $script:ArtemisPreviewFrontends) $preferences.Frontend

$fpsChoices = @(Get-ConfigChoices ([ordered]@{
    '20' = '20 FPS（省资源）'
    '30' = '30 FPS（均衡）'
    '60' = '60 FPS（流畅，默认）'
    custom = '自定义'
}))
$fpsKey = if ($preferences.DisplayFps -in @(20, 30, 60)) { [string]$preferences.DisplayFps } else { 'custom' }
$frameRate = Add-ConfigChoice '显示帧率上限：' 481 210 $fpsChoices $fpsKey
$customFps = New-Object Windows.Forms.NumericUpDown
$customFps.Location = New-Object Drawing.Point(370, 481)
$customFps.Size = New-Object Drawing.Size(90, 28)
$customFps.Minimum = 1
$customFps.Maximum = 240
$customFps.DecimalPlaces = 0
$customFps.Value = $preferences.DisplayFps
$customFps.AccessibleName = '自定义帧率上限'
$form.Controls.Add($customFps)

$fpsUnit = New-Object Windows.Forms.Label
$fpsUnit.Location = New-Object Drawing.Point(470, 485)
$fpsUnit.Size = New-Object Drawing.Size(120, 28)
$fpsUnit.Text = 'FPS（1–240）'
$form.Controls.Add($fpsUnit)

function Update-ConfigFrameRate {
    $enabled = ((Get-ConfigSelectedKey $frontend) -eq 'artemis')
    $frameRate.Enabled = $enabled
    $fpsUnit.Enabled = $enabled
    $customFps.Enabled = ($enabled -and (Get-ConfigSelectedKey $frameRate) -eq 'custom')
}
$frameRate.Add_SelectedIndexChanged({ Update-ConfigFrameRate })
$frontend.Add_SelectedIndexChanged({ Update-ConfigFrameRate })
Update-ConfigFrameRate

$hostMemory = "当前电脑：$([Environment]::ProcessorCount) 个逻辑处理器。"
try {
    $memoryGB = [Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
    $hostMemory = "当前电脑：$([Environment]::ProcessorCount) 个逻辑处理器，${memoryGB} GB 内存。"
} catch { }
$note = New-Object Windows.Forms.Label
$note.Location = New-Object Drawing.Point(23, 527)
$note.Size = New-Object Drawing.Size(575, 68)
$note.Text = "$hostMemory`r`n关闭并重启模拟器后生效。帧率上限适用于 ArtemisOS 自定义窗口。`r`n模拟运营商仅用于测试。取消勾选可恢复本程序停用的 Google 应用。"
$form.Controls.Add($note)

$save = New-Object Windows.Forms.Button
$save.Text = '保存配置'
$save.Location = New-Object Drawing.Point(385, 605)
$save.Size = New-Object Drawing.Size(100, 34)
$save.Add_Click({
    try {
        $chosenProfile = foreach ($key in $script:ArtemisPreviewProfiles.Keys) {
            if ($buttons[$key].Checked) { $key }
        }
        $selectedFps = Get-ConfigSelectedKey $frameRate
        $chosenFps = if ($selectedFps -eq 'custom') { [int]$customFps.Value } else { [int]$selectedFps }
        $chosenGraphics = Get-ConfigSelectedKey $graphics
        $chosenDevice = Get-ConfigSelectedKey $renderDevice
        if ($chosenGraphics -in @('vulkan_intel', 'vulkan_amd')) {
            [void](Get-ArtemisSelectedVulkanDevice -Renderer $chosenGraphics -DeviceId $chosenDevice)
        }
        $chosen = @{
            Profile = $chosenProfile
            Cleanup = if ($cleanup.Checked) { '1' } else { '0' }
            VideoCompat = if ($videoCompat.Checked) { '1' } else { '0' }
            Carrier = Get-ConfigSelectedKey $carrier
            Graphics = $chosenGraphics
            GraphicsDevice = $chosenDevice
            Resolution = Get-ConfigSelectedKey $resolution
            Frontend = Get-ConfigSelectedKey $frontend
            DisplayFps = $chosenFps
        }
        $changes = @{}
        foreach ($key in $chosen.Keys) {
            if ($chosen[$key] -ne $preferences.$key) { $changes[$key] = $chosen[$key] }
        }
        Write-ArtemisPreviewPreferences $root $changes
        [void][Windows.Forms.MessageBox]::Show($form, '配置已保存，关闭并重新启动模拟器后生效。', $title, 'OK', 'Information')
        $form.DialogResult = 'OK'
        $form.Close()
    } catch {
        [void][Windows.Forms.MessageBox]::Show($form, "保存配置失败：$($_.Exception.Message)", $title, 'OK', 'Error')
    }
})
$form.Controls.Add($save)

$cancel = New-Object Windows.Forms.Button
$cancel.Text = '取消'
$cancel.Location = New-Object Drawing.Point(495, 605)
$cancel.Size = New-Object Drawing.Size(100, 34)
$cancel.DialogResult = 'Cancel'
$form.Controls.Add($cancel)
$form.AcceptButton = $save
$form.CancelButton = $cancel
try { [void]$form.ShowDialog() } finally { $form.Dispose() }
