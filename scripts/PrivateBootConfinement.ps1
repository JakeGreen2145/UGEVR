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

function Read-PinnedBootText([string]$Path, $Sha256, [int]$MaxBytes = 1MB) {
    $item = Get-PlainBootItem $Path
    if ($item.Length -gt $MaxBytes -or $Sha256 -isnot [string] -or $Sha256 -cnotmatch '^[a-f0-9]{64}$') {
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
    $content = [Text.UTF8Encoding]::new($false,$true).GetString($raw)
    if ($content.StartsWith([string][char]0xfeff, [StringComparison]::Ordinal)) { return $content.Substring(1) }
    return $content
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

# Private input accepts only quoted KeyValues strings and balanced objects.
# Directives, conditions, comments, unknown escapes and trailing tokens refuse.
function Read-BootKeyValues([string]$Text) {
    $lexer = [regex]'\G[ \t\r\n]*(?:"((?:[^"\\\x00-\x1f\x7f]|\\["\\])*)"|([{}])|(\z))'
    $offset = 0
    function Read-BootToken([ref]$Cursor) {
        $match = $lexer.Match($Text, $Cursor.Value)
        if (!$match.Success) { throw 'Unsupported Steam KeyValues token.' }
        $Cursor.Value += $match.Length
        if ($match.Groups[1].Success) {
            return @{ Kind='string'; Value=[regex]::Replace($match.Groups[1].Value, '\\(["\\])', '$1') }
        }
        if ($match.Groups[2].Success) { return @{ Kind=$match.Groups[2].Value } }
        return @{ Kind='end' }
    }
    function Read-BootObject([ref]$Cursor, [int]$Depth) {
        if ($Depth -gt 16) { throw 'Steam KeyValues nesting limit exceeded.' }
        $entries = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
        while ($true) {
            $key = Read-BootToken $Cursor
            if ($key.Kind -eq '}') { return ,$entries }
            if ($key.Kind -ne 'string' -or !$key.Value -or $entries.ContainsKey($key.Value)) {
                throw 'Unexpected or duplicate Steam KeyValues key.'
            }
            $value = Read-BootToken $Cursor
            switch ($value.Kind) {
                'string' { $entries.Add($key.Value, $value.Value) }
                '{' { $entries.Add($key.Value, (Read-BootObject $Cursor ($Depth + 1))) }
                default { throw 'Expected a Steam KeyValues value.' }
            }
        }
    }
    $cursor = [ref]$offset
    $name = Read-BootToken $cursor
    if ($name.Kind -ne 'string' -or (Read-BootToken $cursor).Kind -ne '{') {
        throw 'Expected one Steam KeyValues document.'
    }
    $body = Read-BootObject $cursor 1
    if ((Read-BootToken $cursor).Kind -ne 'end') { throw 'Surplus Steam KeyValues document content.' }
    return @{ Name=$name.Value; Body=$body }
}

function Assert-BootSteamLibrary([string]$Text, [string]$Steam) {
    $document = Read-BootKeyValues $Text
    $library = $document.Body['0']
    if ($document.Name -cne 'libraryfolders' -or $document.Body.Count -ne 1 -or
        $library -isnot [Collections.Generic.Dictionary[string,object]]) {
        throw 'Expected one complete Steam library record at index 0.'
    }
    foreach ($key in $library.Keys) {
        if ($key -ceq 'apps') { continue }
        if ($key -cnotin @('path','label','contentid','totalsize','update_clean_bytes','time_last_update_verified') -or
            $library[$key] -isnot [string]) {
            throw 'Unsupported Steam library record field.'
        }
    }
    $apps = $library['apps']
    if ($apps -isnot [Collections.Generic.Dictionary[string,object]] -or !$apps.ContainsKey('250820')) {
        throw 'Expected a complete Steam library apps record for SteamVR.'
    }
    foreach ($app in $apps.GetEnumerator()) {
        if ($app.Key -cnotmatch '^[1-9][0-9]*$' -or $app.Value -isnot [string] -or $app.Value -cnotmatch '^[0-9]+$') {
            throw 'Unsupported Steam library app entry.'
        }
    }
    $path = $library['path']
    if ($path -isnot [string] -or $path.Replace('/','\') -cne $Steam -or
        (Get-PlainBootItem $path -Directory).FullName -cne $Steam) {
        throw 'Steam library path does not match the pinned Steam root.'
    }
}

function Assert-BootRuntimeTree([string]$Runtime, $Inventory) {
    if (@(Compare-Object @('files','directories') @($Inventory.PSObject.Properties.Name) -CaseSensitive).Count -or
        $Inventory.directories -isnot [array] -or $Inventory.files -isnot [pscustomobject]) {
        throw 'Invalid private runtime tree inventory.'
    }
    $files = $Inventory.files.PSObject.Properties
    $seenFiles = 0
    $directories = [Collections.Generic.List[string]]::new()
    foreach ($item in Get-BootInventory $Runtime) {
        $relative = $item.FullName.Substring($Runtime.Length + 1).Replace('\','/')
        if ($item.Name -like '*.vrdrivermanifest' -or $item.Name -like 'driver_*.dll') {
            throw 'Private runtime contains another discoverable driver.'
        }
        if ($item.PSIsContainer) {
            $directories.Add($relative)
            continue
        }
        if ($item -isnot [IO.FileInfo] -or $item.LinkType -or
            @(Get-Item -LiteralPath $item.FullName -Stream '*' -ErrorAction Stop |
                Where-Object Stream -CNE ':$DATA').Count) {
            throw "Unexpected runtime file type, link or named stream: $relative"
        }
        $entry = $files[$relative]
        if ($null -eq $entry -or $entry.Name -cne $relative) {
            throw "Unexpected private runtime file: $relative"
        }
        $row = $entry.Value
        if (@(Compare-Object @('size','sha256') @($row.PSObject.Properties.Name) -CaseSensitive).Count -or
            ($row.size -isnot [int] -and $row.size -isnot [long]) -or $item.Length -ne $row.size) {
            throw "Invalid runtime file record or changed size: $relative"
        }
        Assert-BootFilePin $item.FullName $row.sha256
        $seenFiles++
    }
    if ($seenFiles -ne @($files).Count -or $directories.Count -ne $Inventory.directories.Count -or
        @(Compare-Object @($Inventory.directories) $directories -CaseSensitive).Count) {
        throw 'Private runtime tree has missing files or different directories.'
    }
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
    Assert-BootSteamLibrary (Read-PinnedBootText $libraries $Binding.steamLibrarySha256) $steam
    $appManifest = Join-Path $steam 'steamapps\appmanifest_250820.acf'
    $app = Read-BootKeyValues (Read-PinnedBootText $appManifest $Binding.steamAppManifestSha256)
    if ($app.Name -cne 'AppState' -or $app.Body['appid'] -cne '250820' -or $app.Body['installdir'] -cne 'SteamVR') {
        throw 'Steam app manifest does not identify the exact SteamVR directory.'
    }
    $null = Get-PlainBootItem (Join-Path $runtime 'drivers') -Directory
    if (@(Get-ChildItem -LiteralPath (Join-Path $runtime 'drivers') -Force).Count) {
        throw 'Private runtime contains built-in driver entries.'
    }
    Assert-BootRuntimeTree $runtime $Binding.runtimeInventory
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
    $binding = Read-PinnedBootText $Path $Sha256 -MaxBytes 16MB | ConvertFrom-Json
    if ($binding.schema -cne 'ugevr.private_boot.v1' -or
        @(Compare-Object @('schema','runtime','steamLibrarySha256','steamAppManifestSha256',
            'driverManifestSha256','driverSha256','images','runtimeInventory') @($binding.PSObject.Properties.Name) -CaseSensitive).Count) {
        throw 'Invalid private boot input binding.'
    }
    return $binding
}
