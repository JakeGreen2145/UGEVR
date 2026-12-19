function Get-IsolatedSteamVRDisabledDrivers([string]$Runtime) {
    $root = Join-Path $Runtime 'drivers'
    $driverRoot = Get-Item -LiteralPath $root -ErrorAction Stop
    if (!$driverRoot.PSIsContainer -or ($driverRoot.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Expected an ordinary SteamVR driver directory.'
    }
    $directories = @(Get-ChildItem -LiteralPath $root -Directory -Force -ErrorAction Stop)
    if (!$directories.Count) { throw 'SteamVR driver inventory is empty.' }
    $drivers = @('null')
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
            $drivers += $identity.ToLowerInvariant()
        }
    }
    return @($drivers | Sort-Object -Unique)
}

function Assert-IsolatedSteamVRDriverSettings($Settings,[string[]]$DisabledDrivers) {
    if ($Settings.steamvr.forcedDriver -cne 'unityvrtest' -or
        $Settings.steamvr.activateMultipleDrivers -isnot [bool] -or $Settings.steamvr.activateMultipleDrivers -or
        $Settings.driver_unityvrtest.enable -isnot [bool] -or !$Settings.driver_unityvrtest.enable) {
        throw 'Expected a single forced unityvrtest driver.'
    }
    $actual = @($Settings.PSObject.Properties.Name | Where-Object { $_ -like 'driver_*' -and $_ -ne 'driver_unityvrtest' })
    $expected = @($DisabledDrivers | ForEach-Object { "driver_$_" })
    if (Compare-Object $expected $actual) { throw 'Unexpected isolated driver settings inventory.' }
    foreach ($name in $expected) {
        $section = $Settings.PSObject.Properties[$name].Value
        if ($section.enable -isnot [bool] -or $section.enable) {
            throw "Isolated settings must disable $name"
        }
    }
}
