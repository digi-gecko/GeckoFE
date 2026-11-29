param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CleanImage.ps1')
. (Join-Path $PSScriptRoot 'TestHelpers.ps1')

$fixturePath = 'Software\GeckoFE-TimeZone-Test-' + [guid]::NewGuid().ToString('N')
$fixture = $null
$system = $null
$software = $null
$definition = $null
$settings = $null
try {
    $fixture = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($fixturePath)
    $system = $fixture.CreateSubKey('SYSTEM')
    $software = $fixture.CreateSubKey('SOFTWARE')
    $definition = $software.CreateSubKey('Microsoft\Windows NT\CurrentVersion\Time Zones\GMT Standard Time')
    $settings = $system.CreateSubKey('ControlSet001\Control\TimeZoneInformation')
    # REG_TZI_FORMAT: UTC+0 winter, UTC+1 summer, last Sundays of October/March.
    $rules = New-Object byte[] 44
    [Array]::Copy([BitConverter]::GetBytes([int]-60), 0, $rules, 8, 4)
    $standard = [uint16[]]@(0, 10, 0, 5, 2, 0, 0, 0)
    $daylight = [uint16[]]@(0, 3, 0, 5, 1, 0, 0, 0)
    for ($index = 0; $index -lt 8; $index++) {
        [Array]::Copy([BitConverter]::GetBytes($standard[$index]), 0, $rules, 12 + 2 * $index, 2)
        [Array]::Copy([BitConverter]::GetBytes($daylight[$index]), 0, $rules, 28 + 2 * $index, 2)
    }
    $definition.SetValue('TZI', $rules, [Microsoft.Win32.RegistryValueKind]::Binary)
    foreach ($name in @('Bias', 'StandardBias', 'DaylightBias')) {
        $value = 0
        if ($name -eq 'DaylightBias') { $value = -60 }
        $settings.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]::DWord)
    }
    $standardBytes = [byte[]]$rules[12..27]
    $daylightBytes = [byte[]]$rules[28..43]
    $settings.SetValue('StandardStart', $standardBytes, [Microsoft.Win32.RegistryValueKind]::Binary)
    $settings.SetValue('DaylightStart', $daylightBytes, [Microsoft.Win32.RegistryValueKind]::Binary)
    $check = { Assert-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet001' }
    & $check
    if ($null -ne $settings.GetValue('TimeZoneKeyName', $null)) { throw 'Verification must not write a missing time-zone ID.' }
    $settings.SetValue('TimeZoneKeyName', 'GMT Standard Time')
    & $check
    $settings.SetValue('TimeZoneKeyName', 'Pacific Standard Time')
    Assert-Rejected $check 'Incorrect time-zone ID accepted.'
    $settings.DeleteValue('TimeZoneKeyName')
    foreach ($name in @('DynamicDaylightTimeDisabled', 'DisableAutoDaylightTimeSet')) {
        $settings.SetValue($name, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        Assert-Rejected $check 'Disabled daylight saving accepted.'
        $settings.DeleteValue($name)
    }
    $settings.SetValue('Bias', 480, [Microsoft.Win32.RegistryValueKind]::DWord)
    Assert-Rejected $check 'Eight-hour offset accepted.'
    $settings.SetValue('Bias', 0, [Microsoft.Win32.RegistryValueKind]::DWord)
    $settings.DeleteValue('DaylightBias')
    Assert-Rejected $check 'Missing daylight offset accepted.'
    $settings.SetValue('DaylightBias', -60, [Microsoft.Win32.RegistryValueKind]::DWord)
    $settings.SetValue('StandardStart', (New-Object byte[] 16), [Microsoft.Win32.RegistryValueKind]::Binary)
    Assert-Rejected $check 'Incorrect daylight transition accepted.'
    $settings.SetValue('StandardStart', $standardBytes, [Microsoft.Win32.RegistryValueKind]::Binary)
    & $check
    $settings.SetValue('TimeZoneKeyName', 'GMT Standard Time')
    $settings.SetValue('DynamicDaylightTimeDisabled', 1, [Microsoft.Win32.RegistryValueKind]::DWord)
    $settings.SetValue('DisableAutoDaylightTimeSet', 1, [Microsoft.Win32.RegistryValueKind]::DWord)
    $settings.SetValue('ActiveTimeBias', -60, [Microsoft.Win32.RegistryValueKind]::DWord)
    Assert-Rejected $check 'DISM UK settings with disabled daylight saving accepted before configuration.'
    $settings.SetValue('DaylightBias', 0, [Microsoft.Win32.RegistryValueKind]::DWord)
    $settings.SetValue('StandardStart', (New-Object byte[] 16), [Microsoft.Win32.RegistryValueKind]::Binary)
    $settings.SetValue('DaylightStart', (New-Object byte[] 16), [Microsoft.Win32.RegistryValueKind]::Binary)
    Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet001'
    Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet001'
    & $check
    foreach ($name in @('DynamicDaylightTimeDisabled', 'DisableAutoDaylightTimeSet')) {
        if ($settings.GetValueKind($name) -ne [Microsoft.Win32.RegistryValueKind]::DWord -or
            [int]$settings.GetValue($name, -1) -ne 0) {
            throw "Daylight-saving configuration did not persist: $name"
        }
    }
    if ([int]$settings.GetValue('ActiveTimeBias') -ne -60) { throw 'Daylight-saving configuration changed the current seasonal bias.' }
    $settings.SetValue('Bias', 480, [Microsoft.Win32.RegistryValueKind]::DWord)
    Assert-Rejected $check 'Incorrect time-zone offset accepted before configuration.'
    Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet001'
    & $check
    $settings.SetValue('TimeZoneKeyName', 'Pacific Standard Time')
    Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet001'
    & $check
    $second = $system.CreateSubKey('ControlSet002\Control\TimeZoneInformation')
    try {
        $second.SetValue('DaylightBias', 0, [Microsoft.Win32.RegistryValueKind]::DWord)
        Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet002'
        Assert-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet002'
    }
    finally { $second.Dispose() }
    Assert-Rejected { Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet003' } 'Missing time-zone settings were silently created.'
    $definition.SetValue('TZI', (New-Object byte[] 43), [Microsoft.Win32.RegistryValueKind]::Binary)
    Assert-Rejected $check 'Malformed offline time-zone definition accepted.'
    Assert-Rejected { Set-WinPETimeZone -SystemKey $system -SoftwareKey $software -ControlSet 'ControlSet001' } 'Malformed definition used for provisioning.'
    Write-Host 'PASS: complete UK provisioning from zeroed DISM daylight bias/transitions and disabled DST; idempotence; two control sets; incorrect zone/offset repair; strict verification; preserved active bias; malformed/missing settings rejection. Only a private HKCU fixture was changed.'
}
finally {
    foreach ($key in @($settings, $definition, $software, $system, $fixture)) {
        if ($null -ne $key) { $key.Dispose() }
    }
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($fixturePath, $false)
}
