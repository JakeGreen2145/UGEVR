# Read-only staging receipt for the named diagnostic headset profiles.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$driver='diagnostics/test-hmd-driver'
$probe='diagnostics/VRProbe/bin/Release/net10.0'
$paths=@(
    "$driver/driver/bin/win64/driver_unityvrtest.dll", "$probe/VRProbe.exe", "$probe/VRProbe.dll",
    "$probe/VRProbe.deps.json", "$probe/VRProbe.runtimeconfig.json", "$probe/openvr_api.dll",
    "$driver/pose.txt", "$driver/profiles.json", "$driver/chaperone_info.vrchap",
    "$driver/driver/driver.vrdrivermanifest", "$driver/driver/resources/settings/default.vrsettings",
    "$driver/driver/resources/input/legacy.json", "$driver/driver/resources/input/unityvrtest_profile.json"
)
$pins=[ordered]@{}
foreach ($path in $paths) {
    $file=Get-Item -LiteralPath (Join-Path $repo $path)
    if ($file.PSIsContainer -or !$file.Length -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a nonempty regular profile input: $path"
    }
    $pins[$path]=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$sha=[Security.Cryptography.SHA256]::Create()
try {
    $record=ConvertTo-Json -InputObject $pins -Compress
    $fingerprint=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($record))).Replace('-','').ToLowerInvariant()
} finally { $sha.Dispose() }
[pscustomobject]@{
    inputSha256=$fingerprint
    files=$pins
    build=$pins[$paths[0]]+'/'+$pins[$paths[1]]+'/'+$pins[$paths[2]]
    chaperoneSha256=$pins["$driver/chaperone_info.vrchap"]
}
