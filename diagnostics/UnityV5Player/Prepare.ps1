# Offline only. Stage a fresh controlled project and run the native and CLR
# compilation checks. Optional CPU WARP checks. Never launch Unity.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$CheckWarp,
    [switch]$ScriptedXR,
    [switch]$Camera,
    [switch]$Transport,
    [Parameter(Mandatory)][string]$Root
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$version = (Get-Item -LiteralPath $Editor).VersionInfo.ProductVersion
if ($version -cne '2019.4.31f1_bd5abf232a62') { throw "Unknown editor $version" }
$data = Join-Path (Split-Path $Editor -Parent) Data
$api = Join-Path $data PluginAPI
$hashes = [ordered]@{}
foreach ($name in 'IUnityInterface.h','IUnityGraphics.h','IUnityGraphicsD3D12.h') {
    $hashes[$name] = (Get-FileHash -LiteralPath "$api\$name").Hash
}
if ($hashes['IUnityInterface.h'] -ne 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239' -or
    $hashes['IUnityGraphics.h'] -ne 'D5DDC8DA1DE0BDE01348B8DBD59D0BAC3D4FEE0902D248AD8186917F21416618' -or
    $hashes['IUnityGraphicsD3D12.h'] -ne '585E123386A0F1C238911CC7013D8091059DDC1D1E0C3D0683D1BB9F20B888D4') {
    throw 'Unexpected editor PluginAPI header set'
}
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$project = (New-Item -ItemType Directory -Path $Root).FullName
$plugin = "$project\Assets\Plugins\x86_64"
$null = New-Item -ItemType Directory -Path $plugin,"$project\Assets\Editor","$project\Packages","$project\ProjectSettings"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
if ($Transport) { $Camera = $true }
$fixture = if ($Camera) { "$PSScriptRoot\..\UnityV5Camera" } else { $PSScriptRoot }
$player = if ($Transport) { "$PSScriptRoot\..\UnityV5Transport" } else { $fixture }
Copy-Item -LiteralPath "$player\V5PlayerProbe.cs" -Destination "$project\Assets"
Copy-Item -LiteralPath "$fixture\BuildV5Player.cs" -Destination "$project\Assets\Editor"
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $project
try {
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) winrt)
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','/O2',"/I$api")
    $hostFlags = $flags
    $native = @()
    $managedInputs = @()
    $extraModes = @()
    $kind = 'v5-player'
    if ($ScriptedXR -or $Camera) {
        $kind = 'v5-scripted'
        $flags += '/DUGEVR_SCRIPTED_XR'
        $native = @("$PSScriptRoot\..\UnityV5Scripted\Script.cpp", "$PSScriptRoot\..\UnityV5OpenXR\StagedD3D12OpenXR.cpp")
        foreach ($source in 'D3D12Transfer','OpenXRFrame','OpenXRD3D12Frame','OpenXRD3D12Session') {
            $native += "$repo\src\$source.cpp"
        }
        if ($Camera) {
            $kind = 'v5-camera'
            $flags += '/DUGEVR_V5_CAMERA'
            foreach ($source in 'V5StereoCamera','OpenXRD3D11Handoff','OpenXRStereo','CameraOffset',
                                'TrackingMath','EyeProjection','CameraCurrentScope','UnityValue') {
                Copy-Item -LiteralPath "$repo\src\$source.cs" -Destination "$project\Assets"
                $managedInputs += "Assets\$source.cs"
            }
        } else {
            Copy-Item -LiteralPath "$PSScriptRoot\..\UnityV5Scripted\Prediction.cs" -Destination "$project\Assets"
            $managedInputs += 'Assets\Prediction.cs'
            $extraModes = 'revision','generation','number','time','epoch'
        }
    }
    $name = 'UgevrV5Player'
    $bridge = "$PSScriptRoot\Probe.cpp"
    if ($Transport) {
        $kind = 'v5-transport'
        $name = 'UgevrV5Transport'
        $bridge = "$repo\src\V5RenderTransport.cpp"
        Copy-Item -LiteralPath "$repo\src\V5RenderTransport.cs" -Destination "$project\Assets"
        $managedInputs += "Assets\V5RenderTransport.cs"
        # Link the opt-in host DLL without any scripted code as a separate check.
        $null = New-Item -ItemType Directory -Path "$project\HostOnly"
        & $tools.Compiler @hostFlags /LD /DUGEVR_V5_PLAYER "$PSScriptRoot\..\UnityV5Copy\Copy.cpp" $bridge @($native[1..($native.Length-1)]) "/FeHostOnly\$name.dll" /link /Brepro
        if ($LASTEXITCODE) { throw 'Host DLL compilation failed' }
        $exports = & (Join-Path (Split-Path $tools.Compiler) 'dumpbin.exe') /exports /imports "HostOnly\$name.dll"
        if ($LASTEXITCODE -or !($exports -match '\bV5Bind\b') -or !($exports -match '\bV5Predict\b') -or
            ($exports -match 'Fixture|ProbePredict|openxr_loader|openvr_api')) { throw 'Unexpected host DLL surface' }
        'PASS host-only DLL imports and exports'
        $flags += '/DUGEVR_V5_FIXTURE'
    }
    & $tools.Compiler @flags /LD /DUGEVR_V5_PLAYER "$PSScriptRoot\..\UnityV5Copy\Copy.cpp" $bridge @native "/Fe$name.dll" /link /Brepro
    if ($LASTEXITCODE) { throw 'Plugin compilation failed' }
    if ($CheckWarp) {
        & $tools.Compiler @flags "$PSScriptRoot\Checks.cpp" "$name.lib" d3d12.lib dxgi.lib /FeChecks.exe
        if ($LASTEXITCODE) { throw 'WARP test compilation failed' }
        $modes = 'pass','pixels','reset','max','thread','late','boot','pending','marker',
                 'issuer','wrongId','sealed','duplicate'
        if ($Camera) { $modes = 'pass','swapped','stale','revision','pending','late','boot','issuer' }
        if ($Transport) { $modes = 'pass','late','boot','skip','local','loss','stopping','batchLoss','batch','marker','pending','stop','reset','private','wrong','max','revision','swapped','unbound' }
        if ($Transport) {
            & $tools.Compiler @flags /LD /DWARP_HOST "$PSScriptRoot\Checks.cpp" "$name.lib" d3d12.lib dxgi.lib /FeWarpHost.dll
            if ($LASTEXITCODE) { throw 'Managed WARP host compilation failed' }
            & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /nowarn:0649 /out:ManagedChecks.exe /main:ManagedChecks `
                "$repo\tests\OpenXRBuiltInSurface.cs" "$fixture\OwnerChecks.cs" "$player\ManagedChecks.cs" `
                @($managedInputs | Where-Object { $_ -ne 'Assets\CameraCurrentScope.cs' })
            if ($LASTEXITCODE) { throw 'Managed WARP test compilation failed' }
            $extraModes = @('managed')
        }
        foreach ($mode in ($modes + $extraModes)) {
            $start = [Diagnostics.ProcessStartInfo]::new("$project\Checks.exe", $mode)
            if ($mode -eq 'managed') { $start = [Diagnostics.ProcessStartInfo]::new("$project\ManagedChecks.exe") }
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $proc = [Diagnostics.Process]::Start($start)
            try {
                if (!$proc.WaitForExit(15000)) { $proc.Kill(); throw "WARP $mode timeout" }
                $proc.WaitForExit()
                $proc.StandardOutput.ReadToEnd() | Set-Content "$project\$mode.out"
                $proc.StandardError.ReadToEnd() | Set-Content "$project\$mode.err"
                Get-Content "$project\$mode.out"
                if ($proc.ExitCode -ne 0) { throw "WARP $mode exit $($proc.ExitCode) $(Get-Content "$project\$mode.err")" }
                "PASS WARP $mode"
            } finally { $proc.Dispose() }
        }
    }
    $managed = "$data\Managed"
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /warnaserror /out:References.dll `
        "/r:$managed\UnityEditor.dll" "/r:$managed\UnityEngine\UnityEngine.CoreModule.dll" "/r:$managed\UnityEngine\UnityEngine.dll" `
        Assets\V5PlayerProbe.cs Assets\Editor\BuildV5Player.cs @managedInputs
    if ($LASTEXITCODE) { throw 'Managed references failed' }
    Copy-Item -LiteralPath ".\$name.dll" -Destination $plugin
    $inputs = [ordered]@{}
    foreach ($file in (Get-ChildItem Assets,Packages,ProjectSettings -File -Recurse)) {
        $inputs[$file.FullName.Substring($project.Length+1)] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $receipt = [ordered]@{
        editor=$version; editorPath=(Get-Item -LiteralPath $Editor).FullName
        headers=$hashes; inputs=$inputs; probe=$kind
        editorHash=(Get-FileHash -LiteralPath $Editor).Hash
        submitted=$false
    }
    $receipt | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 "$project\preflight.json"
    "Prepared $project. Offline only. Preflight SHA256 $((Get-FileHash -LiteralPath "$project\preflight.json").Hash)"
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
}
