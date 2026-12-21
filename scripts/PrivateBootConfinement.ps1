# Static checks only. A false or incomplete observation must stop before vrmonitor.
function Get-PlainBootItem([string]$Path, [switch]$Directory) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Substring(2).Contains(':') -or
        (($Path -split '[\\/]') | Where-Object { $_ -match '[ .]$' })) {
        throw "Expected a plain absolute local boot path: $Path"
    }
    $full = [IO.Path]::GetFullPath($Path)
    if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($full)).DriveType -ne [IO.DriveType]::Fixed) {
        throw "Boot path is not on a fixed local volume: $Path"
    }
    $item = Get-Item -LiteralPath $full -Force -ErrorAction Stop
    if ($item.PSIsContainer -ne $Directory.IsPresent) { throw "Unexpected boot path type: $Path" }
    $ancestor = $item
    while ($ancestor) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Linked boot path: $($ancestor.FullName)"
        }
        if ($ancestor.PSIsContainer) { $ancestor = $ancestor.Parent } else { $ancestor = $ancestor.Directory }
    }
    return $item
}

function Get-BootInventory([string]$Root) {
    # Check a child before descending into it. Never recurse through a reparse point.
    foreach ($item in Get-ChildItem -LiteralPath $Root -Force -ErrorAction Stop) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Linked boot inventory entry: $($item.FullName)"
        }
        $item
        if ($item.PSIsContainer) { Get-BootInventory $item.FullName }
    }
}

function Assert-BootFilePin([string]$Path, $Sha256) {
    $item = Get-PlainBootItem $Path
    if ($Sha256 -isnot [string] -or $Sha256 -cnotmatch '^[a-f0-9]{64}$' -or
        (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $Sha256) {
        throw "Unverified boot file: $Path"
    }
}

function Read-PinnedBootText([string]$Path, $Sha256) {
    $item = Get-PlainBootItem $Path
    if ($item.Length -gt 1MB -or $Sha256 -isnot [string] -or $Sha256 -cnotmatch '^[a-f0-9]{64}$') {
        throw "Invalid boot text pin or size: $Path"
    }
    $stream = [IO.File]::Open($item.FullName,'Open','Read','Read')
    try {
        if ($stream.Length -ne $item.Length) { throw "Boot input size changed: $Path" }
        $raw = [byte[]]::new($item.Length)
        $offset = 0
        while ($offset -lt $raw.Length) {
            $count = $stream.Read($raw,$offset,($raw.Length-$offset))
            if (!$count) { throw "Truncated boot input: $Path" }
            $offset += $count
        }
        if ($stream.ReadByte() -ne -1) { throw "Boot input grew: $Path" }
    } finally { $stream.Dispose() }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actual = [BitConverter]::ToString($sha.ComputeHash($raw)).Replace('-','').ToLowerInvariant() }
    finally { $sha.Dispose() }
    if ($raw.Length -ne $item.Length -or $actual -cne $Sha256) { throw "Unverified boot file: $Path" }
    return [Text.UTF8Encoding]::new($false,$true).GetString($raw).TrimStart([char]0xfeff)
}

function Get-BootPlatformSources {
    $steam = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction Stop).SteamPath
    $runtime = Join-Path $steam 'steamapps\common\SteamVR'
    $installed = @()
    foreach ($key in @(
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 250820',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 250820'
    )) {
        if (Test-Path -LiteralPath $key) {
            $location = (Get-ItemProperty -LiteralPath $key -Name InstallLocation -ErrorAction Stop).InstallLocation
            if (!$location) { throw 'SteamVR registration has no exact install path.' }
            $installed += $location
        }
    }
    $defaultRegistry = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'openvr\openvrpaths.vrpath'
    return @{ Steam=$steam; Runtime=$runtime; Installed=$installed; DefaultRegistry=$defaultRegistry }
}

function Assert-PrivateBootInventory($Binding, $Platform, [string]$Repo) {
    $runtime = (Get-PlainBootItem $Binding.runtime -Directory).FullName
    $steam = (Get-PlainBootItem $Platform.Steam -Directory).FullName
    foreach ($path in @($Platform.Runtime) + @($Platform.Installed)) {
        if ((Get-PlainBootItem $path -Directory).FullName -ne $runtime) {
            throw 'Steam or registered runtime can select a different SteamVR tree.'
        }
    }
    $registryParent = Split-Path $Platform.DefaultRegistry -Parent
    $local = (Get-PlainBootItem (Split-Path $registryParent -Parent) -Directory).FullName
    if (Get-ChildItem -LiteralPath $local -Force -ErrorAction Stop |
        Where-Object Name -EQ (Split-Path $registryParent -Leaf)) {
        $registryParent = (Get-PlainBootItem $registryParent -Directory).FullName
        if (Get-ChildItem -LiteralPath $registryParent -Force -ErrorAction Stop |
            Where-Object Name -EQ (Split-Path $Platform.DefaultRegistry -Leaf)) {
            throw 'An independent default OpenVR registry could supply additional driver paths.'
        }
    }
    # An alternate Steam library would provide a separate broker search root.
    $libraries = Join-Path $steam 'steamapps\libraryfolders.vdf'
    $libraryLines = (Read-PinnedBootText $libraries $Binding.steamLibrarySha256) -split '\r?\n'
    $libraryRows = @($libraryLines | Select-String -Pattern '^\s*"path"\s+"([^"]+)"\s*$' -CaseSensitive)
    $libraryKeys = @($libraryLines | Select-String -Pattern '"path"')
    if ($libraryRows.Count -ne 1 -or $libraryKeys.Count -ne 1 -or
        (Get-PlainBootItem ($libraryRows[0].Matches[0].Groups[1].Value.Replace('\\','\')) -Directory).FullName -ne $steam) {
        throw 'Steam library inventory is absent, ambiguous, or includes another root.'
    }
    $appManifest = Join-Path $steam 'steamapps\appmanifest_250820.acf'
    $appLines = (Read-PinnedBootText $appManifest $Binding.steamAppManifestSha256) -split '\r?\n'
    $appId = @($appLines | Select-String -Pattern '^\s*"appid"\s+"([^"]+)"\s*$' -CaseSensitive)
    $installDir = @($appLines | Select-String -Pattern '^\s*"installdir"\s+"([^"]+)"\s*$' -CaseSensitive)
    if ($appId.Count -ne 1 -or $appId[0].Matches[0].Groups[1].Value -cne '250820' -or
        $installDir.Count -ne 1 -or $installDir[0].Matches[0].Groups[1].Value -cne 'SteamVR') {
        throw 'Steam app manifest does not identify the exact SteamVR directory.'
    }
    $null = Get-PlainBootItem (Join-Path $runtime 'drivers') -Directory
    if (@(Get-ChildItem -LiteralPath (Join-Path $runtime 'drivers') -Force).Count) {
        throw 'Private runtime contains built-in driver entries.'
    }
    if (@(Get-BootInventory $runtime | Where-Object {
        $_.Name -like '*.vrdrivermanifest' -or $_.Name -like 'driver_*.dll'
    }).Count) { throw 'Private runtime contains another discoverable driver.' }
    $driver = (Get-PlainBootItem (Join-Path $Repo 'diagnostics\test-hmd-driver\driver') -Directory).FullName
    $manifest = Join-Path $driver 'driver.vrdrivermanifest'
    $binary = Join-Path $driver 'bin\win64\driver_unityvrtest.dll'
    $provider = Read-PinnedBootText $manifest $Binding.driverManifestSha256 | ConvertFrom-Json
    Assert-BootFilePin $binary $Binding.driverSha256
    if ($provider.name -cne 'unityvrtest' -or $provider.directory -isnot [string] -or
        $provider.directory -cne '' -or $provider.resourceOnly -isnot [bool] -or $provider.resourceOnly -or
        $provider.hmd_presence -isnot [array] -or $provider.hmd_presence.Count -ne 1 -or
        $provider.hmd_presence[0] -cne '*.*' -or @($provider.other_presence | Where-Object { $null -ne $_ }).Count) {
        throw 'Expected only the local unityvrtest provider.'
    }
    $discoverable = @(Get-BootInventory $driver | Where-Object {
        $_.Name -like '*.vrdrivermanifest' -or $_.Name -like '*.dll'
    } | ForEach-Object FullName)
    if (@(Compare-Object @($manifest,$binary) $discoverable -CaseSensitive).Count) {
        throw 'Simulator contains an unexpected provider manifest or DLL.'
    }
    $images = @('bin\win64\vrmonitor.exe','bin\win64\vrserver.exe','bin\win64\vrcompositor.exe',
        'bin\vrwebhelper\win64\vrwebhelper.exe','bin\vrclient_x64.dll')
    if (@(Compare-Object $images @($Binding.images.PSObject.Properties.Name) -CaseSensitive).Count) {
        throw 'Missing or extra private SteamVR image pins.'
    }
    foreach ($image in $images) {
        Assert-BootFilePin (Join-Path $runtime $image) $Binding.images.PSObject.Properties[$image].Value
    }
    return $runtime
}

function Read-PrivateBootBinding([string]$Path,[string]$Sha256) {
    $binding = Read-PinnedBootText $Path $Sha256 | ConvertFrom-Json
    if ($binding.schema -cne 'ugevr.private_boot.v1' -or
        @(Compare-Object @('schema','runtime','steamLibrarySha256','steamAppManifestSha256',
            'driverManifestSha256','driverSha256','images') @($binding.PSObject.Properties.Name) -CaseSensitive).Count) {
        throw 'Invalid private boot input binding.'
    }
    return $binding
}
