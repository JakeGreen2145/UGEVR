$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$out = New-Item -ItemType Directory -Force "$root\build\PowerShellPose"
Push-Location $out.FullName
try {
    # Build only the existing pose publisher exports in this private directory.
    & cl.exe /nologo /W4 /WX /O2 /std:c++17 /EHs /LD "/I$root\sdk\include" "/I$root\sdk\host" "$root\sdk\host\PosePublisher.cpp" "$root\src\OpenVrPoseHost.cpp" /Fe:UnityVRRenderBridge.dll
    if ($LASTEXITCODE) { throw 'Native publisher compilation failed' }
    & dotnet build "$root\sdk\managed\UGEVR.Pose.csproj" -c Release -f net35 --source $root -p:Platform=AnyCPU -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Pose client build failed' }
    Copy-Item -LiteralPath "$root\sdk\managed\bin\Release\net35\UGEVR.Pose.dll" -Destination $out.FullName -Force
    $csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $sources = @("$root\src\OpenVrPoseHost.cs","$root\src\CameraOffset.cs","$root\src\TrackingMath.cs","$root\tests\LuaBridge\Host\FrameOwner.cs")
    & $csc /nologo /warnaserror /target:library /out:Owner.dll @sources
    if ($LASTEXITCODE) { throw 'Frame owner compilation failed' }
    $automation = [System.Management.Automation.PowerShell].Assembly.Location
    & $csc /nologo /warnaserror /platform:x64 /reference:Owner.dll /reference:UGEVR.Pose.dll "/reference:$automation" "/resource:$PSScriptRoot\Observe.ps1,Observe.ps1" /out:ExternalHost.exe "$root\sdk\examples\OpenVrPoseRegistration.cs" "$PSScriptRoot\ExternalHost.cs"
    if ($LASTEXITCODE) { throw 'External host compilation failed' }
    & .\ExternalHost.exe
    if ($LASTEXITCODE) { throw "Script host exit $LASTEXITCODE" }
} finally { Pop-Location }
