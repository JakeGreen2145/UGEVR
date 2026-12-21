# Static fixtures only. No Steam, Valve binaries or process discovery.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/PrivateBootConfinement.ps1"
. "$PSScriptRoot/../diagnostics/RecenterPanelValidation/SimulatorPreflight.ps1"
$parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = Join-Path $parent ('ugevr-boot-confinement-' + [guid]::NewGuid().ToString('N'))
$steam = Join-Path $root 'steam'
$runtime = Join-Path $steam 'steamapps\common\SteamVR'
$driver = Join-Path $root 'repo\diagnostics\test-hmd-driver\driver'
$manifest = Join-Path $driver 'driver.vrdrivermanifest'
$defaultRegistry = Join-Path $root 'local\openvr\openvrpaths.vrpath'
$library = Join-Path $steam 'steamapps\libraryfolders.vdf'
$link = Join-Path $runtime 'drivers\external'
function Put([string]$Path,[string]$Value) {
    $null = [IO.Directory]::CreateDirectory((Split-Path $Path -Parent))
    [IO.File]::WriteAllText($Path,$Value)
    return (Get-FileHash -LiteralPath $Path).Hash.ToLowerInvariant()
}
function Refuse([scriptblock]$Call,[string]$Message) {
    try { & $Call | Out-Null } catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw }
        return
    }
    throw "Expected static refusal: $Message"
}
try {
    $null = [IO.Directory]::CreateDirectory((Join-Path $runtime 'drivers'))
    $null = [IO.Directory]::CreateDirectory((Split-Path $defaultRegistry -Parent))
    $images = [ordered]@{}
    foreach ($name in 'bin\win64\vrmonitor.exe','bin\win64\vrserver.exe','bin\win64\vrcompositor.exe',
        'bin\vrwebhelper\win64\vrwebhelper.exe','bin\vrclient_x64.dll') {
        $images[$name] = Put (Join-Path $runtime $name) $name
    }
    $libraryText = '"path" "' + $steam.Replace('\','\\') + '"'
    $providerText = '{"name":"unityvrtest","directory":"","resourceOnly":false,"hmd_presence":["*.*"]}'
    $bind = [pscustomobject]@{
        schema='ugevr.private_boot.v1'; runtime=$runtime
        steamLibrarySha256=(Put $library $libraryText)
        steamAppManifestSha256=(Put (Join-Path $steam 'steamapps\appmanifest_250820.acf') ('"appid" "250820"' + [Environment]::NewLine + '"installdir" "SteamVR"'))
        driverManifestSha256=(Put $manifest $providerText)
        driverSha256=(Put (Join-Path $driver 'bin\win64\driver_unityvrtest.dll') 'private provider')
        images=[pscustomobject]$images
    }
    $pinPath = Join-Path $root 'pin.json'
    $pin = Put $pinPath ($bind | ConvertTo-Json -Depth 4)
    $bind = Read-PrivateBootBinding $pinPath $pin
    $platform = @{Steam=$steam;Runtime=$runtime;Installed=@($runtime);DefaultRegistry=$defaultRegistry}
    $repo = Join-Path $root 'repo'
    if ((Assert-PrivateBootInventory $bind $platform $repo) -cne $runtime) { throw 'Confined path mismatch' }
    if ((Get-IsolatedSteamVRDisabledDrivers $runtime -ProviderFreeRuntime) -cne 'null') { throw 'Wrong private state' }
    Refuse { Get-IsolatedSteamVRDisabledDrivers $runtime } 'inventory is empty'
    Refuse { Read-PrivateBootBinding $pinPath ('0' * 64) } 'Unverified boot file'
    'PASS private synthetic runtime binds only unityvrtest; ordinary boot still refuses empty drivers'

    $builtIn = Join-Path $runtime 'drivers\unapproved'
    $null = [IO.Directory]::CreateDirectory($builtIn)
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'built-in driver entries'
    [IO.Directory]::Delete($builtIn)
    $alternate = Join-Path $runtime 'bin\driver_other.dll'
    $null = Put $alternate 'foreign provider'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'another discoverable driver'
    [IO.File]::Delete($alternate)
    $extraManifest = Join-Path $driver 'extra.vrdrivermanifest'
    $null = Put $extraManifest '{}'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'unexpected provider manifest or DLL'
    [IO.File]::Delete($extraManifest)
    $bind.driverManifestSha256 = Put $manifest '{"name":"unityvrtest","directory":"..","resourceOnly":false,"hmd_presence":["*.*"]}'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'local unityvrtest provider'
    $bind.driverManifestSha256 = Put $manifest $providerText
    'PASS reject extra manifests, DLLs, directories and a re-pinned escaping provider'

    $null = Put $defaultRegistry '{}'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'independent default OpenVR registry'
    [IO.File]::Delete($defaultRegistry)
    $platform.Installed = @($root)
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'select a different SteamVR tree'
    $platform.Installed = @($runtime)
    $bind.steamLibrarySha256 = Put $library ($libraryText + [Environment]::NewLine + $libraryText)
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'ambiguous'
    $bind.steamLibrarySha256 = Put $library $libraryText
    Refuse { Get-PlainBootItem (Join-Path $runtime '..\SteamVR') -Directory } 'plain absolute local'
    'PASS refuse default registration, alternate runtime, ambiguous libraries and aliased spelling'

    $boot = Join-Path $repo ('evidence\openvr-' + ('1' * 32))
    $config = Join-Path $boot 'config'
    $logs = Join-Path $boot 'logs'
    $null = [IO.Directory]::CreateDirectory($logs)
    $registry = Join-Path $boot 'openvrpaths.vrpath'
    $settings = '{"steamvr":{"forcedDriver":"unityvrtest","activateMultipleDrivers":false,"requireHmd":true,"neverKillProcesses":true},"driver_unityvrtest":{"enable":true},"driver_null":{"enable":false}}'
    $null = Put (Join-Path $config 'steamvr.vrsettings') $settings
    $null = Put (Join-Path $boot 'bootstrap-settings.json') $settings
    $paths = @{ jsonid='vrpathreg'; version=1; runtime=@($runtime); external_drivers=@($driver); config=@($config); log=@($logs) }
    $overrides = @{ Paths=$registry; Config=$config; Logs=$logs; Runtime=$runtime }
    $null = Put $registry ($paths | ConvertTo-Json)
    $null = Get-PanelSimulatorConfig $repo $overrides -ProviderFreeRuntime
    $paths.external_drivers += $root
    $null = Put $registry ($paths | ConvertTo-Json)
    Refuse { Get-PanelSimulatorConfig $repo $overrides -ProviderFreeRuntime } 'Unexpected OpenVR path registry'
    $paths.external_drivers = @($driver)
    $paths.another_driver_source = @($root)
    $null = Put $registry ($paths | ConvertTo-Json)
    Refuse { Get-PanelSimulatorConfig $repo $overrides -ProviderFreeRuntime } 'Unexpected private boot registry'
    'PASS private registry binds exactly one provider before monitor dispatch'

    $outside = Join-Path $root 'outside'
    $null = [IO.Directory]::CreateDirectory($outside)
    $null = New-Item -ItemType Junction -Path (Join-Path $runtime 'linked') -Target $outside -ErrorAction Stop
    $nestedLink = Join-Path $runtime 'linked'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'Linked boot inventory entry'
    [IO.Directory]::Delete($nestedLink)
    Refuse { Get-PlainBootItem '\\server\SteamVR' -Directory } 'plain absolute local'
    'PASS refuse reparse paths and remote runtime roots'
} finally {
    if ($nestedLink -and (Test-Path -LiteralPath $nestedLink)) { [IO.Directory]::Delete($nestedLink) }
    if ((Split-Path $root -Parent).TrimEnd('\') -ne $parent.TrimEnd('\') -or
        (Split-Path $root -Leaf) -cnotmatch '^ugevr-boot-confinement-[a-f0-9]{32}$') { throw 'Unexpected fixture cleanup root' }
    if (Test-Path -LiteralPath $root) {
        $null = @(Get-BootInventory $root)
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
