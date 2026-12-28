param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion, [string]$PluginPath,
    [switch]$IncludeScheduler)
[void]$PSBoundParameters.Remove('IncludeScheduler')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if ($PluginPath) {
    $PluginPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PluginPath)
    [void]$PSBoundParameters.Remove('PluginPath')
}
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$process = $null
Push-Location $output.FullName
try {
    $revision = '522254181faf188efa8b50c3e3bf6fce720b26e4'
    $hashes = @{
        'IUnityGraphics.h' = 'E95A8AC359897B5746494DB84AE594D6F59F3709C2EC20BD869D592ED4BBF4F7'
        'IUnityGraphicsD3D12.h' = '7E6322A1F280E4D7DEA9AA567E5085875F05AC373C1DC134D4DADC7985C21617'
        'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    }
    foreach ($name in $hashes.Keys) {
        $url = "https://raw.githubusercontent.com/Unity-Technologies/NativeRenderingPlugin/$revision/PluginSource/source/Unity/$name"
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $name -TimeoutSec 30
        if ((Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash -ne $hashes[$name]) {
            throw "Unexpected Unity header contents for $name"
        }
    }
    # WRL's ComPtr is in the Windows SDK's sibling winrt directory.
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $flags = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD','/I.'
    $adapter = (Join-Path $repo 'src\UnityD3D12Adapter.cpp'), (Join-Path $repo 'src\D3D12Transfer.cpp')
    $vrs = 'FoveatedShadingRateImage','D3D12ShadingRateImageUploader','D3D12FoveatedVrsBridge' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    $depthCapture = 'D3D12DepthMotionCapture','D3D12DepthMotionSubmitBridge' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    $xr = 'OpenXRFrame','OpenXRD3D12Frame','OpenXRD3D12Instance','OpenXRD3D12Session','UnityD3D12OpenXR' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    $xr += & "$PSScriptRoot\Get-OpenXRInputSources.ps1"
    & $tools.Compiler @flags /LD /FeUgevrUnityD3D12.dll @xr @adapter @vrs @depthCapture (Join-Path $repo 'src\UnityD3D12Plugin.cpp') (Join-Path $repo 'src\OpenVRD3D12Submission.cpp') `
        (Join-Path $repo 'src\UnityD3D12Producer.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'Unity plugin compilation failed.' }
    $tests = 'Adapter','Plugin'
    if ($IncludeScheduler) { $tests += 'Scheduler','SchedulerShutdown','SchedulerXR','SchedulerXRDestroy' }
    foreach ($test in $tests) {
        if ($test -eq 'Scheduler') {
            & $tools.Compiler @flags /LD /FeSchedulerFixture.dll d3d12.lib dxgi.lib `
                (Join-Path $repo 'tests\native\UnityD3D12SchedulerFixture.cpp') `
                (Join-Path $repo 'tests\native\UnityD3D12OpenXRFixture.cpp')
            if ($LASTEXITCODE -ne 0) { throw 'D3D12 scheduler fixture compilation failed.' }
            & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror /out:Scheduler.exe `
                (Join-Path $repo 'src\UnityD3D12Scheduler.cs') (Join-Path $repo 'tests\UnityD3D12SchedulerContract.cs') `
                (Join-Path $repo 'src\UnityD3D12OpenXR.cs') (Join-Path $repo 'tests\UnityD3D12OpenXRContract.cs') `
                (Join-Path $repo 'src\UnityD3D12OpenVROwner.cs') (Join-Path $repo 'tests\UnityD3D12OpenVROwnerContract.cs') `
                (Join-Path $repo 'src\UnityD3D12OpenVRFixtureHost.cs') (Join-Path $repo 'src\UnityD3D12FixtureTextures.cs')
        } elseif ($test -notlike 'Scheduler*') {
            # The plugin contract must resolve the DLL exports, with no implementation linked in.
            $sources = @()
            if ($test -eq 'Adapter') { $sources = $adapter }
            & $tools.Compiler @flags "/Fe$test.exe" d3d12.lib dxgi.lib @sources (Join-Path $repo "tests\native\UnityD3D12${test}Contract.cpp")
        }
        if ($LASTEXITCODE -ne 0) { throw "D3D12 $test compilation failed." }
        $exe = if ($test -like 'Scheduler*') { 'Scheduler' } else { $test }
        $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $output.FullName "$exe.exe"))
        if ($test -eq 'SchedulerShutdown') { $start.Arguments = 'shutdown' }
        if ($test -eq 'SchedulerXR') { $start.Arguments = 'xr' }
        if ($test -eq 'SchedulerXRDestroy') { $start.Arguments = 'xr destroy' }
        $start.WorkingDirectory = $output.FullName
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $process = [Diagnostics.Process]::Start($start)
        if (-not $process.WaitForExit(30000)) {
            $process.Kill()
            [void]$process.WaitForExit(2000)
            throw "D3D12 WARP $test timed out."
        }
        Write-Output $process.StandardOutput.ReadToEnd().Trim()
        if ($process.ExitCode -ne 0) { throw "D3D12 WARP $test checks failed. $($process.StandardError.ReadToEnd())" }
        $process.Dispose()
        $process = $null
    }
    if ($PluginPath) {
        [IO.File]::Copy((Join-Path $output.FullName 'UgevrUnityD3D12.dll'), $PluginPath)
    }
} finally {
    if ($process) { $process.Dispose() }
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
