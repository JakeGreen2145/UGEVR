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
    $libraryRecord = '"path" "' + $steam.Replace('\','\\') + '"'
    $libraryRecord = '"0" { ' + $libraryRecord + ' "label" "" "contentid" "1" "apps" { "250820" "1234" } }'
    $libraryText = '"libraryfolders" { ' + $libraryRecord + ' }'
    $providerText = '{"name":"unityvrtest","directory":"","resourceOnly":false,"hmd_presence":["*.*"]}'
    $support = Join-Path $runtime 'bin\win64\support.dll'
    $supportPin = Put $support 'runtime dependency'
    $runtimeInventory = [pscustomobject]@{
        directories=@('bin','bin/win64','bin/vrwebhelper','bin/vrwebhelper/win64','drivers')
        files=[pscustomobject]@{}
    }
    foreach ($file in $images.Keys) {
        $runtimeInventory.files | Add-Member -NotePropertyName ($file.Replace('\','/')) -NotePropertyValue @{
            size=(Get-Item -LiteralPath (Join-Path $runtime $file)).Length; sha256=$images[$file]
        }
    }
    $runtimeInventory.files | Add-Member -NotePropertyName 'bin/win64/support.dll' -NotePropertyValue @{
        size=(Get-Item -LiteralPath $support).Length; sha256=$supportPin
    }
    $bind = [pscustomobject]@{
        schema='ugevr.private_boot.v1'; runtime=$runtime
        steamLibrarySha256=(Put $library $libraryText)
        steamAppManifestSha256=(Put (Join-Path $steam 'steamapps\appmanifest_250820.acf') '"AppState" { "appid" "250820" "installdir" "SteamVR" }')
        driverManifestSha256=(Put $manifest $providerText)
        driverSha256=(Put (Join-Path $driver 'bin\win64\driver_unityvrtest.dll') 'private provider')
        images=[pscustomobject]$images; runtimeInventory=$runtimeInventory
    }
    $pinPath = Join-Path $root 'pin.json'
    $pin = Put $pinPath ($bind | ConvertTo-Json -Depth 7)
    $bind = Read-PrivateBootBinding $pinPath $pin
    $platform = @{Steam=$steam;Runtime=$runtime;Installed=@($runtime);DefaultRegistry=$defaultRegistry}
    $repo = Join-Path $root 'repo'
    if ((Assert-PrivateBootInventory $bind $platform $repo) -cne $runtime) { throw 'Confined path mismatch' }
    if ((Get-IsolatedSteamVRDisabledDrivers $runtime -ProviderFreeRuntime) -cne 'null') { throw 'Wrong private state' }
    Refuse { Get-IsolatedSteamVRDisabledDrivers $runtime } 'inventory is empty'
    Refuse { Read-PrivateBootBinding $pinPath ('0' * 64) } 'Unverified boot file'
    'PASS private synthetic runtime binds only unityvrtest; ordinary boot still refuses empty drivers'

    $extra = Join-Path $runtime 'bin\win64\unlisted.dll'
    $null = Put $extra 'extra runtime code'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'Unexpected private runtime file'
    [IO.File]::Delete($extra)
    $null = Put $support 'changed dependency'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'Unverified boot file'
    [IO.File]::Delete($support)
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'missing files'
    $null = Put $support 'runtime dependency'
    $extraDir = Join-Path $runtime 'bin\extra'
    $null = [IO.Directory]::CreateDirectory($extraDir)
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'different directories'
    [IO.Directory]::Delete($extraDir)
    $null = New-Item -ItemType HardLink -Path $extra -Target $support -ErrorAction Stop
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'file type, link or named stream'
    [IO.File]::Delete($extra)
    Set-Content -LiteralPath $support -Stream 'extra' -Value 'unlisted stream'
    Refuse { Assert-PrivateBootInventory $bind $platform $repo } 'named stream'
    Remove-Item -LiteralPath $support -Stream 'extra'
    'PASS full runtime inventory refuses extra, changed, missing, hard-linked and named-stream entries'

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
    foreach ($case in @(
        @{Text=('"libraryfolders" { '+$libraryRecord+' "1" {} }'); Error='one complete Steam library'}
        @{Text=('"libraryfolders" { '+$libraryRecord+' '+$libraryRecord+' }'); Error='duplicate'}
        @{Text=($libraryText+' {}'); Error='Surplus'}
        @{Text=$libraryText.Substring(0,$libraryText.Length-1); Error='Unexpected'}
        @{Text=($libraryText+' // unsupported comment'); Error='Unsupported Steam KeyValues token'}
        @{Text=($libraryText.Replace('"label" ""','"extra" {}')); Error='Unsupported Steam library record field'}
        @{Text=($libraryText.Replace('"label" ""','"Path" "unused"')); Error='duplicate'}
        @{Text=($libraryText.Replace('"250820" "1234"','')); Error='complete Steam library apps'}
        @{Text=($libraryText.Replace('"label" ""','"label" "\q"')); Error='Unsupported Steam KeyValues token'}
        @{Text=($libraryText.Replace($steam.Replace('\','\\'),$root.Replace('\','\\'))); Error='pinned Steam root'}
    )) {
        $bind.steamLibrarySha256 = Put $library $case.Text
        Refuse { Assert-PrivateBootInventory $bind $platform $repo } $case.Error
    }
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
    $nestedLink = Join-Path $runtime 'linked'
    $null = New-Item -ItemType Junction -Path $nestedLink -Target $outside -ErrorAction Stop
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
