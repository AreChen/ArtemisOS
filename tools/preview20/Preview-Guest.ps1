function Initialize-ArtemisPreviewCarrier([string]$ImagePath, [string]$Carrier) {
    $mapPath = Join-Path $ImagePath 'data\misc\modem_simulator\etc\modem_simulator\files\numeric_operator.xml'
    [xml]$map = [IO.File]::ReadAllText($mapPath)
    $operators = $map.SelectSingleNode('/resources/string-array[@name="numeric_to_operator"]')
    if (!$operators) { throw 'Unexpected Android 17 modem operator table.' }
    $names = @{ '46000' = 'China Mobile=CMCC'; '46001' = 'China Unicom=UNICOM'; '46003' = 'China Telecom=CTCC' }
    $changed = $false
    foreach ($numeric in $names.Keys) {
        if ($operators.SelectSingleNode("item[@numeric='$numeric']")) { continue }
        $item = $map.CreateElement('item')
        $item.SetAttribute('numeric', $numeric)
        $item.InnerText = $names[$numeric]
        [void]$operators.AppendChild($item)
        $changed = $true
    }
    if ($changed) {
        $pending = $mapPath + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
        try { $map.Save($pending); [IO.File]::Replace($pending, $mapPath, [NullString]::Value) }
        finally { if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) } }
    }
    return New-ArtemisSimProfile $Carrier $ImagePath
}

function Initialize-ArtemisPreviewLocale([string]$Adb, [string]$Serial) {
    & $Adb -s $Serial shell cmd locale set-device-locale zh-Hans-CN | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Unable to set the initial device language.' }
    & $Adb -s $Serial shell settings put global auto_time_zone 0 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Unable to switch to the fixed time zone.' }
    & $Adb -s $Serial shell cmd alarm set-timezone Asia/Shanghai | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Unable to set Asia/Shanghai.' }
    $locale = & $Adb -s $Serial shell cmd locale get-device-locale
    $timezone = & $Adb -s $Serial shell getprop persist.sys.timezone
    if ($locale -notmatch 'zh-Hans-CN' -or $timezone -ne 'Asia/Shanghai') { throw 'Android reports an unexpected language or time zone.' }
}

function Initialize-ArtemisPreviewApps([string]$Adb, [string]$Serial, [string]$Data, [string]$Cleanup) {
    $optional = @('com.google.android.apps.docs','com.google.android.gm','com.google.android.apps.maps',
        'com.google.android.youtube','com.google.android.apps.youtube.music','com.google.android.apps.photos')
    $state = Join-Path $Data 'managed-google-apps.txt'
    $managed = @()
    if ([IO.File]::Exists($state)) {
        $managed = @([IO.File]::ReadAllLines($state) | Where-Object { $_ -in $optional })
    }
    if ($Cleanup -ne '1' -and !$managed.Count) { return }
    $installed = @(& $Adb -s $Serial shell pm list packages | ForEach-Object { $_ -replace '^package:', '' })
    if ($LASTEXITCODE -ne 0) { throw 'Unable to list Android packages.' }
    $disabled = @(& $Adb -s $Serial shell pm list packages -d | ForEach-Object { $_ -replace '^package:', '' })
    if ($LASTEXITCODE -ne 0) { throw 'Unable to list disabled Android packages.' }
    foreach ($app in $optional) {
        if ($Cleanup -eq '1' -and $app -in $installed -and $app -notin $disabled) {
            $response = & $Adb -s $Serial shell pm disable-user --user 0 $app
            if ($LASTEXITCODE -ne 0 -or $response -notmatch 'disabled-user') { throw "Unable to disable $app." }
            $managed = @($managed + $app | Select-Object -Unique)
        } elseif ($Cleanup -ne '1' -and $app -in $managed) {
            if ($app -in $disabled) {
                $response = & $Adb -s $Serial shell pm enable --user 0 $app
                if ($LASTEXITCODE -ne 0 -or $response -notmatch 'enabled') { throw "Unable to enable $app." }
            }
            $managed = @($managed | Where-Object { $_ -ne $app })
        } else { continue }
        [IO.File]::WriteAllLines($state, [string[]]$managed)
    }
}
