param([string]$UnityManaged)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$out = New-Item -ItemType Directory -Force "$root\build\TrackedRig"
Push-Location $out.FullName
try {
    & cl.exe /nologo /W4 /WX /O2 /std:c++17 /EHs /LD "/I$root\sdk\include" "/I$root\sdk\host" "$root\sdk\host\PosePublisher.cpp" "$PSScriptRoot\host.cpp" /Fe:TrackedHost.dll
    if ($LASTEXITCODE) { throw 'Controlled host compilation failed' }
    & dotnet restore $PSScriptRoot --source $root -p:Platform=AnyCPU -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Restore failed' }
    & dotnet build $PSScriptRoot -c Release -p:Platform=AnyCPU --no-restore
    if ($LASTEXITCODE) { throw 'Example compilation failed' }
    foreach ($target in 'net35','net10.0') {
        $bin = "$PSScriptRoot\bin\Release\$target"
        Copy-Item -LiteralPath "$($out.FullName)\TrackedHost.dll" -Destination $bin -Force
        & "$bin\TrackingExample.exe"
        if ($LASTEXITCODE) { throw "Tracking checks failed for $target" }
    }
    if ($UnityManaged) {
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library /out:TrackedComponents.dll `
            "/reference:$UnityManaged\UnityEngine.dll" "/reference:$UnityManaged\UnityEngine.CoreModule.dll" `
            "/reference:$root\sdk\managed\bin\Release\net35\UGEVR.Pose.dll" `
            "$root\src\CameraOffset.cs" "$root\src\TrackingMath.cs" "$root\sdk\tracking\AuthoredRig.cs"
        if ($LASTEXITCODE) { throw 'Unity reference compilation failed' }
        Write-Host 'Compiled the component against Unity references without executing Unity.'
    }
} finally { Pop-Location }
