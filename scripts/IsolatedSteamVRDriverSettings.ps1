function Get-IsolatedSteamVRDisabledDrivers([string]$Runtime, [switch]$ProviderFreeRuntime) {
    $root = Join-Path $Runtime 'drivers'
    $driverRoot = Get-Item -LiteralPath $root -ErrorAction Stop
    if (!$driverRoot.PSIsContainer -or ($driverRoot.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Expected an ordinary SteamVR driver directory.'
    }
    if ($ProviderFreeRuntime) {
        if (@(Get-ChildItem -LiteralPath $root -Force -ErrorAction Stop).Count) {
            throw 'Private runtime contains built-in driver entries.'
        }
        return 'null'
    }
    $directories = @(Get-ChildItem -LiteralPath $root -Directory -Force -ErrorAction Stop)
    if (!$directories.Count) { throw 'SteamVR driver inventory is empty.' }
    $drivers = @()
    foreach ($directory in $directories) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected runtime driver reparse point $($directory.FullName)"
        }
        $manifestPath = Join-Path $directory.FullName 'driver.vrdrivermanifest'
        if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
            throw "Missing runtime driver manifest $manifestPath"
        }
        if ((Get-Item -LiteralPath $manifestPath).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected runtime driver manifest reparse point $manifestPath"
        }
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        foreach ($identity in @($directory.Name,$manifest.name)) {
            if ($identity -isnot [string] -or $identity -notmatch '^[a-zA-Z0-9_-]+$' -or $identity -eq 'unityvrtest') {
                throw "Unexpected runtime driver identity in $manifestPath"
            }
        }
        # The provider name is case-sensitive even on a case-insensitive disk.
        # PowerShell cannot safely represent two case aliases in one settings object.
        if ($manifest.name -ne $directory.Name -or $manifest.name -in $drivers -or
            ($manifest.name -eq 'null' -and $manifest.name -cne 'null')) {
            throw "Ambiguous runtime driver identity in $manifestPath"
        }
        $drivers += $manifest.name
    }
    if ('null' -notin $drivers) { $drivers += 'null' }
    return @($drivers | Sort-Object)
}

function Assert-IsolatedSteamVRDriverSettings($Settings,[string[]]$DisabledDrivers) {
    if ($Settings.steamvr.forcedDriver -cne 'unityvrtest' -or
        $Settings.steamvr.activateMultipleDrivers -isnot [bool] -or $Settings.steamvr.activateMultipleDrivers -or
        $Settings.driver_unityvrtest.enable -isnot [bool] -or !$Settings.driver_unityvrtest.enable) {
        throw 'Expected a single forced unityvrtest driver.'
    }
    $actual = @($Settings.PSObject.Properties.Name | Where-Object { $_ -like 'driver_*' })
    $expected = @($DisabledDrivers | ForEach-Object { "driver_$_" })
    if (Compare-Object ($expected + 'driver_unityvrtest') $actual -CaseSensitive) { throw 'Unexpected isolated driver settings inventory.' }
    foreach ($name in $expected) {
        $section = $Settings.PSObject.Properties[$name].Value
        if ($section.enable -isnot [bool] -or $section.enable) {
            throw "Isolated settings must disable $name"
        }
    }
}
