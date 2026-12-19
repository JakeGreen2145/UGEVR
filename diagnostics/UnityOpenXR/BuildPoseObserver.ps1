param([Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$UnityManaged)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").ProviderPath
$injector = "$Payload\BepInEx\plugins\UnityVRInjector\UnityVRInjector.dll"
$core = "$Payload\BepInEx\core\BepInEx.dll"
$out = New-Item -ItemType Directory -Path $OutputDirectory
& dotnet build "$repo\sdk\managed\UGEVR.Pose.csproj" -c Release -f net35 -p:Platform=AnyCPU -v:q
if ($LASTEXITCODE) { throw 'SDK build failed' }
Copy-Item -LiteralPath "$repo\sdk\managed\bin\Release\net35\UGEVR.Pose.dll" -Destination $out.FullName
$refs = @($injector,$core,"$out\UGEVR.Pose.dll","$UnityManaged\UnityEngine.dll","$UnityManaged\UnityEngine.CoreModule.dll") |
    ForEach-Object { "/reference:$_" }
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library `
    "/out:$out\PoseObserver.dll" @refs "$repo\sdk\examples\OpenVrPoseRegistration.cs" "$PSScriptRoot\PoseObserver.cs"
if ($LASTEXITCODE) { throw 'Independent pose observer build failed' }
