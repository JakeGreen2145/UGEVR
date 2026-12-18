param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$process = $null
Push-Location $output.FullName
try {
    # WRL's ComPtr is in the Windows SDK's sibling winrt directory.
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeSubmission.exe d3d12.lib dxgi.lib `
        (Join-Path $repo 'src\D3D12Transfer.cpp') (Join-Path $repo 'src\OpenVRD3D12Submission.cpp') (Join-Path $repo 'tests\native\OpenVRD3D12SubmissionContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'D3D12 OpenVR submission compilation failed.' }
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $output.FullName 'Submission.exe'))
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    if (-not $process.WaitForExit(30000)) {
        $process.Kill()
        [void]$process.WaitForExit(2000)
        throw 'D3D12 WARP timed out.'
    }
    Write-Output $process.StandardOutput.ReadToEnd().Trim()
    if ($process.ExitCode -ne 0) { throw "D3D12 WARP OpenVR submission checks failed. $($process.StandardError.ReadToEnd())" }
} finally {
    if ($process) { $process.Dispose() }
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
