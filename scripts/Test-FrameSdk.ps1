param(
    [ValidateSet('PoseSdk','ManagedPoseSdk','ActionSdk','LocalActionSdk','PoseFeedback','DeviceExample')]
    [string]$Suite,
    [switch]$Net10Only
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pose = "$root\sdk\host\PosePublisher.cpp"
$action = "$root\sdk\host\ActionPublisher.cpp"
$cases = [ordered]@{
    PoseSdk = @{ Path='tests\PoseSdk'; Sources=$pose,$action; Native='main'; Exe='pose_test' }
    ManagedPoseSdk = @{ Path='tests\ManagedPoseSdk'; Sources=$pose; Dll='ControlledPose' }
    ActionSdk = @{ Path='sdk\examples\actions'; Sources=$action; Native='native'; Exe='actions'; Dll='ControlledActions' }
    LocalActionSdk = @{ Path='sdk\examples\local-actions'; Sources=$action; Dll='LocalActions' }
    PoseFeedback = @{ Path='sdk\examples\pose-feedback'; Sources=$pose; Host="$root\src\OpenVrPoseHost.cpp"; Dll='UGEVR.OpenXR' }
    DeviceExample = @{ Path='sdk\examples\device'; Sources=$pose; Native='host'; Exe='device' }
}

function Test-Subscription($name, $case) {
    $source = Join-Path $root $case.Path
    $out = New-Item -ItemType Directory -Force "$root\build\$name"
    Push-Location $out.FullName
    try {
        $flags = '/nologo','/W4','/WX','/O2','/UNDEBUG',"/I$root\sdk\include"
        # Use /EHs so the controlled exception across a C callback is caught.
        $cpp = $flags + '/std:c++17','/EHs',"/I$root\sdk\host" + $case.Sources
        if ($case.Native) {
            & cl.exe @flags /TC /c "$source\client.c"
            if ($LASTEXITCODE) { throw "$name C client failed" }
            & cl.exe @cpp "$source\$($case.Native).cpp" client.obj "/Fe:$($case.Exe).exe"
            if ($LASTEXITCODE) { throw "$name native compilation failed" }
            & ".\$($case.Exe).exe"
            if ($LASTEXITCODE) { throw "$name native contract failed" }
        }
        if (!$case.Dll) { return }
        $binding = if ($case.Host) { $case.Host } else { "$source\host.cpp" }
        & cl.exe /LD @cpp $binding "/Fe:$($case.Dll).dll"
        if ($LASTEXITCODE) { throw "$name controlled host failed" }
        $env:PATH = "$($out.FullName);$toolPath"
        $options = @('-p:Platform=AnyCPU','-p:NuGetAudit=false')
        if ($Net10Only) { $options += '-p:TargetFrameworks=net10.0' }
        & dotnet build $source -c Release --source $out.FullName @options
        if ($LASTEXITCODE) { throw "$name managed compilation failed" }
        $program = (Get-Item "$source\*.csproj").BaseName
        if (!$Net10Only) {
            & "$source\bin\Release\net35\$program.exe"
            if ($LASTEXITCODE) { throw "$name net35 failed" }
        }
        & dotnet "$source\bin\Release\net10.0\$program.dll"
        if ($LASTEXITCODE) { throw "$name net10.0 failed" }
    } finally { Pop-Location }
}

$oldPath,$oldInclude,$oldLib = $env:PATH,$env:INCLUDE,$env:LIB
try {
    if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
        $tools = & "$PSScriptRoot\Resolve-BuildTools.ps1"
        $env:INCLUDE,$env:LIB = $tools.Include,$tools.Lib
        $env:PATH = "$(Split-Path $tools.Compiler);$oldPath"
    }
    $toolPath = $env:PATH
    foreach ($name in $cases.Keys) {
        if (!$Suite -or $Suite -eq $name) { Test-Subscription $name $cases[$name] }
    }
} finally {
    $env:PATH,$env:INCLUDE,$env:LIB = $oldPath,$oldInclude,$oldLib
}
