# Static checks only. No DLL loading or runtime startup.
param([Parameter(Mandatory)][string]$RuntimeRoot,
      [Parameter(Mandatory)][string]$Archive,
      [Parameter(Mandatory)][string]$Pins)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $RuntimeRoot).ProviderPath
$driver = Join-Path (Split-Path $PSScriptRoot -Parent) 'diagnostics\test-hmd-driver\driver'
$pin = Get-Content -LiteralPath $Pins -Raw | ConvertFrom-Json
$files = [ordered]@{
    archive = (Resolve-Path -LiteralPath $Archive).ProviderPath
    manifest = Join-Path $root 'steamxr_win64.json'
    loader = Join-Path $root 'bin\win64\openxr_loader.dll'
    client = Join-Path $root 'bin\vrclient_x64.dll'
    server = Join-Path $root 'bin\win64\vrserver.exe'
    monitor = Join-Path $root 'bin\win64\vrmonitor.exe'
    compositor = Join-Path $root 'bin\win64\vrcompositor.exe'
    driver = Join-Path $driver 'bin\win64\driver_unityvrtest.dll'
    driverManifest = Join-Path $driver 'driver.vrdrivermanifest'
    driverSettings = Join-Path $driver 'resources\settings\default.vrsettings'
}
$verified = [ordered]@{}
foreach ($name in $files.Keys) {
    $expected = $pin.sha256.$name
    if ($expected -isnot [string] -or $expected -notmatch '^[0-9a-f]{64}$') {
        throw "Missing SHA256 pin for $name"
    }
    $actual = (Get-FileHash -LiteralPath $files[$name]).Hash
    if ($actual -ne $expected) { throw "SHA256 mismatch for $name" }
    $verified[$name] = $actual
}
$signature = Get-AuthenticodeSignature -LiteralPath $files.loader
if ($signature.Status -ne 'Valid' -or !$signature.SignerCertificate -or
    $signature.SignerCertificate.Thumbprint -ne $pin.loaderSigner) {
    throw 'Loader signature does not match the pinned signer'
}
$manifest = Get-Content -LiteralPath $files.manifest -Raw | ConvertFrom-Json
if ($manifest.file_format_version -cne '1.0.0' -or $manifest.runtime.name -cne 'SteamVR' -or
    $manifest.runtime.VALVE_runtime_is_steamvr -isnot [bool] -or !$manifest.runtime.VALVE_runtime_is_steamvr -or
    $manifest.runtime.library_path -cne 'bin\vrclient_x64.dll') {
    throw 'Expected the SteamVR x64 manifest and relative client path'
}
$driverManifest = Get-Content -LiteralPath $files.driverManifest -Raw | ConvertFrom-Json
if ($driverManifest.name -cne 'unityvrtest') { throw 'Unexpected simulator driver identity' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($files.archive)
try {
    foreach ($entry in 'payload/UGEVR.OpenXR.dll','payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll') {
        if (@($zip.Entries | Where-Object { $_.FullName.Replace('\','/') -ceq $entry }).Count -ne 1) {
            throw "Expected one packaged $entry"
        }
    }
    if ($zip.Entries | Where-Object Name -eq 'openxr_loader.dll') { throw 'Archive contains an OpenXR loader' }
} finally { $zip.Dispose() }
[ordered]@{stage='static-inputs'; files=$files; sha256=$verified
    loaderSigner=$signature.SignerCertificate.Thumbprint; runtimeIsolationVerified=$false} |
    ConvertTo-Json -Depth 4
