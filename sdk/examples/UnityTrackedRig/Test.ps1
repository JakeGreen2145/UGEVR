param([string]$UnityManaged = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$out = New-Item -ItemType Directory -Force "$root\build\CooperativeRig"
Push-Location $out.FullName
try {
    # Only the three publisher exports. No OpenXR loader, renderer or device access.
    & cl.exe /nologo /W4 /WX /O2 /std:c++17 /EHs /LD "/I$root\sdk\include" "/I$root\sdk\host" "$root\sdk\host\PosePublisher.cpp" "$root\src\OpenVrPoseHost.cpp" /Fe:UGEVR.OpenXR.dll
    if ($LASTEXITCODE) { throw 'Pose exports compilation failed' }
    & dotnet restore $PSScriptRoot --source $root -p:Platform=AnyCPU -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Restore failed' }
    & dotnet build $PSScriptRoot -c Release -p:Platform=AnyCPU --no-restore
    if ($LASTEXITCODE) { throw 'Offline compilation failed' }
    $sources = @("$root\src\OpenVrPoseHost.cs", "$root\src\CameraOffset.cs", "$root\src\TrackingMath.cs",
        "$root\sdk\tracking\AuthoredRig.cs", "$PSScriptRoot\CooperativeRigHost.cs",
        "$PSScriptRoot\RigProbe.cs", "$PSScriptRoot\RigChecks.cs")
    $refs = @("$UnityManaged\UnityEngine.dll", "$UnityManaged\UnityEngine.CoreModule.dll",
        "$root\sdk\managed\bin\Release\net35\UGEVR.Pose.dll") | ForEach-Object { "/reference:$_" }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library /out:RigProbe.dll @refs @sources
    if ($LASTEXITCODE) { throw 'Unity reference compilation failed' }
    Write-Host 'Unity component and additive scene coroutine compiled (reference only).'
    foreach ($target in 'net35','net10.0') {
        $bin = "$PSScriptRoot\bin\Release\$target"
        Copy-Item -LiteralPath "$($out.FullName)\UGEVR.OpenXR.dll" -Destination $bin -Force
        & "$bin\Cooperative.exe"
        if ($LASTEXITCODE) { throw "Cooperative checks failed for $target" }
    }
} finally { Pop-Location }
