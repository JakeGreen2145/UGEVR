# Link and exercise the exact packaged DLL using a separate scripted loader.
param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Plugin,
      [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$api = Join-Path (Split-Path $Editor -Parent) 'Data\PluginAPI'
$folder = (New-Item -ItemType Directory -Path $Root).FullName
Copy-Item -LiteralPath $Plugin -Destination $folder
$before = $env:INCLUDE, $env:LIB
Push-Location $folder
try {
    $shader = Get-Content "$PSScriptRoot\Resolve4x.shader" -Raw
    $fragment = [regex]::Match($shader,'(?s)CGINCLUDE(.*?)ENDCG')
    if (!$fragment.Success) { throw 'Missing sample shader' }
    $fragment.Groups[1].Value | Set-Content -Encoding ascii Sample.hlsl
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) winrt)
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','/O2',"/I$api",'/LD','/DUGEVR_V5_CAMERA')
    & $tools.Compiler @flags /DUGEVR_V5_TEST_LOADER /DXR_NO_PROTOTYPES "$repo\diagnostics\UnityV5Scripted\Script.cpp" shell32.lib /Feopenxr_loader.dll
    if ($LASTEXITCODE) { throw 'Loader compilation failed' }
    @('LIBRARY UgevrV5Transport','EXPORTS','UnityPluginLoad','UnityPluginUnload') | Set-Content -Encoding ascii host.def
    & (Join-Path (Split-Path $tools.Compiler) 'lib.exe') /nologo /machine:x64 /def:host.def /out:host.lib
    if ($LASTEXITCODE) { throw 'Plugin import failed' }
    & $tools.Compiler @flags /DUGEVR_V5_FIXTURE /DWARP_HOST /DUGEVR_V5_MONO "$repo\diagnostics\UnityV5Player\Checks.cpp" host.lib d3dcompiler.lib d3d12.lib dxgi.lib /FeWarpHost.dll
    if ($LASTEXITCODE) { throw 'WARP bridge compilation failed' }
    $sources = 'UnityValue','ExistingXr','V5MonoOptions','OpenXRStartup','V5StereoCamera','V5RenderTransport','OpenXRD3D11Handoff','OpenXRStereo','CameraOffset','TrackingMath','EyeProjection' |
        ForEach-Object { "$repo\src\$_.cs" }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library /out:UnityEngine.XRModule.dll "$PSScriptRoot\XRSettings.cs"
    if ($LASTEXITCODE) { throw 'XR callback control compilation failed' }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /nowarn:0649 /define:UGEVR_V5_MONO /out:ManagedChecks.exe /main:ManagedChecks `
        /r:UnityEngine.XRModule.dll "$repo\tests\OpenXRBuiltInSurface.cs" "$repo\diagnostics\UnityV5Camera\OwnerChecks.cs" "$repo\diagnostics\UnityV5Transport\ManagedChecks.cs" @sources
    if ($LASTEXITCODE) { throw 'Managed checks compilation failed' }
    foreach ($mode in 'no-v5','missing','bad-luid','xr-loss','graphics-loss','format-loss','pass','reset','texture','timeout','resize','private','limit','invalid',
                      'target-loss','target-producer','format-producer','target-private','format-private','session-reset','session-timeout',
                      'default-4x','msaa-single','msaa-mixed','msaa-srgb','msaa-unbound','msaa-deferred','msaa-pass','msaa-reset') {
        $dir = (New-Item -ItemType Directory -Path $mode).FullName
        if ($mode -ne 'missing') { Copy-Item -LiteralPath openxr_loader.dll -Destination $dir }
        $start = [Diagnostics.ProcessStartInfo]::new("$folder\ManagedChecks.exe", ('"{0}\openxr_loader.dll" {1}' -f $dir,$mode))
        $start.WorkingDirectory = $folder
        $start.CreateNoWindow = $true
        $start.UseShellExecute = $false
        $start.RedirectStandardError = $true
        $start.RedirectStandardOutput = $true
        if ($mode -eq 'no-v5') { $start.EnvironmentVariables['UGEVR_TEST_NO_V5'] = '1' }
        if ($mode -eq 'bad-luid') { $start.EnvironmentVariables['UGEVR_TEST_BAD_LUID'] = '1' }
        if ($mode -eq 'msaa-pass') {
            $start.Arguments += ' -v5FixtureMSAA4x'
            $start.EnvironmentVariables['UGEVR_TEST_MSAA_CHART'] = '1'
        }
        if ($mode -eq 'resize') { $start.Arguments += ' -v5FixtureResize' }
        if ($mode -eq 'target-loss') { $start.Arguments += ' -v5FixtureTargetLoss' }
        if ($mode -in 'session-reset','msaa-reset') { $start.Arguments += ' -v5FixtureSessionReset' }
        if ($mode -in 'private','target-private','format-private','session-reset','msaa-reset') { $start.EnvironmentVariables['UGEVR_TEST_PRIVATE'] = '1' }
        if ($mode -eq 'invalid') { $start.EnvironmentVariables['UGEVR_TEST_INVALID_EXTENT'] = '1' }
        $process = [Diagnostics.Process]::Start($start)
        try {
            if (!$process.WaitForExit(20000)) { $process.Kill(); throw "$mode timed out" }
            if ($process.ExitCode) { throw "$mode exit $($process.ExitCode) $($process.StandardError.ReadToEnd())" }
        } finally { $process.Dispose() }
        $proof = "$dir\loader.receipt"
        if ($mode -in 'pass','msaa-pass') {
            $lines = Get-Content $proof
            if ($lines.Count -ne 50 -or $lines[48] -ne 'cancel 656790117' -or $lines[49] -ne 'close CCLSI') { throw 'Incomplete cleanup' }
            $suffix = if ($mode -eq 'msaa-pass') { ' resolved=256,256 rgba=63,0,189,255' } else { '' }
            for ($n=1; $n -le 48; ++$n) {
                if ($lines[$n-1] -ne "pair $n $(123456789+($n-1)*11111111) 8192 8192$suffix") { throw "Mismatch at $n" }
            }
        } elseif ($mode -eq 'resize') {
            $lines = Get-Content $proof
            if ($lines.Count -ne 64 -or $lines[63] -ne 'close CCLSCLSI') { throw 'Resize or second session cleanup failed' }
            for ($n=1; $n -le 63; ++$n) {
                $pixels = if ($n -le 60) { 8192 } else { 32768 }
                if ($lines[$n-1] -ne "pair $n $(123456789+($n-1)*11111111) $pixels $pixels") { throw "Mismatch at $n" }
            }
        } elseif ($mode -in 'target-loss','session-reset','msaa-reset') {
            $lines = Get-Content $proof
            if ($mode -in 'session-reset','msaa-reset') {
                if ($lines.Count -ne 11 -or $lines[0] -ne 'session created=1 retired=0' -or
                    $lines[5] -ne 'session created=2 retired=3') { throw 'Session creation boundary failed' }
                $lines = $lines[1..4] + $lines[6..10]
            }
            if ($lines.Count -ne 9 -or $lines[3] -ne 'session retired=3 128x64 CCLS' -or
                $lines[7] -ne 'session retired=6 128x64 CCLSCLS' -or $lines[8] -ne 'close CCLSCLSI') {
                throw 'Target loss boundary or shutdown failed'
            }
            for ($n=1; $n -le 6; ++$n) {
                $index = if ($n -le 3) { $n-1 } else { $n }
                if ($lines[$index] -ne "pair $n $(123456789+($n-1)*11111111) 8192 8192") { throw "Mismatch at $n" }
            }
        } elseif ($mode -in 'private','target-private','format-private') {
            $lines = Get-Content $proof
            if ($lines.Count -ne 2 -or $lines[0] -ne 'pair 1 123456789 8192 8192' -or
                $lines[1] -ne 'close CCLSCLSI') { throw 'Private drain failed' }
        } elseif ($mode -eq 'limit') {
            if ((Get-Content $proof -Raw).Trim() -ne ('close C' + ('CLS' * 4) + 'I')) { throw 'Unbounded replacement' }
        } elseif ($mode -in 'reset','texture','target-producer','format-producer') {
            $lines = Get-Content $proof
            $close = if ($mode -eq 'reset') { 'close CCLSCLSCLSI' } else { 'close CCLSCLSI' }
            if ($lines.Count -ne 3 -or $lines[0] -ne 'cancel 123456789' -or
                $lines[1] -ne 'pair 1 134567900 8192 8192' -or $lines[2] -ne $close) {
                throw "$mode did not retire the old pair before replacement"
            }
        } elseif ($mode -in 'xr-loss','graphics-loss','format-loss','timeout','invalid','session-timeout','msaa-unbound','msaa-deferred') {
            $lines = Get-Content $proof
            if ($lines.Count -ne 2 -or $lines[0] -ne 'cancel 123456789' -or $lines[1] -ne 'close CCLSI') {
                throw 'Ownership loss must cancel without projection and drain'
            }
        } elseif ($mode -in 'bad-luid','default-4x','msaa-single','msaa-mixed','msaa-srgb') {
            if ((Get-Content $proof) -ne 'close CI') { throw 'Instance cleanup not confirmed' }
        } elseif (Test-Path $proof) { throw 'Unexpected loader use' }
        "PASS V5 Mono $mode"
    }
} finally {
    Pop-Location
    $env:INCLUDE, $env:LIB = $before
}
