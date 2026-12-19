param(
    [string]$Editor='C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$RunPlayer
)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot\..\..").ProviderPath
$Editor=(Resolve-Path -LiteralPath $Editor).ProviderPath
$data=Join-Path (Split-Path $Editor -Parent) 'Data'
$run='unity-pose-'+[guid]::NewGuid().ToString('N')
$project=Join-Path $repo "build\$run"
$logs=Join-Path $repo "evidence\$run"
$tools=& "$repo\scripts\Resolve-BuildTools.ps1"
$envInclude=$env:INCLUDE
$envLib=$env:LIB
$offline="$project\offline"
$assets="$project\Assets"
$player="$project\Player"
$timer=[Diagnostics.Stopwatch]::StartNew()

function Invoke-PoseProcess($file,$options,$log,$seconds) {
    $p=Start-Process -FilePath $file -WorkingDirectory $project -WindowStyle Hidden -PassThru -ArgumentList (
        $options + @('-logFile',('"' + $log + '"')))
    $null=$p.Handle
    if(!$p.WaitForExit($seconds*1000)){
        $p.Kill()
        [void]$p.WaitForExit(5000)
        throw "Timed out. See $log"
    }
    return $p.ExitCode
}

Push-Location $repo
try {
    New-Item -ItemType Directory -Path $offline,"$assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
    $env:INCLUDE=$tools.Include
    $env:LIB=$tools.Lib
    & $tools.Compiler /nologo /LD /EHs /std:c++17 /MD /O2 /Isdk\include /Isdk\host 'src\RenderBridge.cpp' 'src\OpenVrPoseHost.cpp' 'sdk\host\PosePublisher.cpp' 'vendor\openvr_api.lib' "/Fe$offline\UnityVRRenderBridge.dll" "/Fo$offline/" /link /MACHINE:X64 /Brepro
    if($LASTEXITCODE){throw 'Shipping bridge build failed'}
    Copy-Item 'vendor\openvr_api.dll' $offline
    & dotnet build sdk/managed/UGEVR.Pose.csproj -c Release -f net35 -p:NuGetAudit=false -v:q
    if($LASTEXITCODE){throw 'SDK build failed'}
    Copy-Item 'sdk\managed\bin\Release\net35\UGEVR.Pose.dll' $offline
    $sdk="$offline\UGEVR.Pose.dll"
    $shared=@('src\OpenVrPoseHost.cs','src\TrackingMath.cs','src\CameraOffset.cs',
        'sdk\examples\OpenVrPoseRegistration.cs',"$PSScriptRoot\PoseScenario.cs")
    $csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $refs=@("$data\Managed\UnityEditor.dll","$data\Managed\UnityEngine\UnityEngine.CoreModule.dll",
        "$data\Managed\UnityEngine\UnityEngine.PhysicsModule.dll","$data\Managed\UnityEngine\UnityEngine.dll",$sdk) |
        ForEach-Object { "/reference:$_" }
    & $csc /nologo /warnaserror /target:library "/out:$offline\check.dll" @refs @shared "$PSScriptRoot\PoseProbe.cs" "$PSScriptRoot\BuildPose.cs"
    if($LASTEXITCODE){throw 'Unity reference compilation failed'}
    & $csc /nologo /warnaserror /platform:x64 /define:OFFLINE "/out:$offline\check.exe" "/reference:$sdk" @shared
    if($LASTEXITCODE){throw 'CLR check build failed'}
    $check=Start-Process -FilePath "$offline\check.exe" -WorkingDirectory $offline -WindowStyle Hidden -PassThru -RedirectStandardOutput "$offline\stdout.txt" -RedirectStandardError "$offline\stderr.txt"
    $null=$check.Handle
    if(!$check.WaitForExit(20000)){$check.Kill();throw 'Standalone CLR timeout'}
    $check.WaitForExit()
    if($check.ExitCode -ne 0){Get-Content "$offline\stderr.txt","$offline\stdout.txt";throw "Standalone CLR exit $($check.ExitCode)"}
    Get-Content "$offline\stdout.txt"
    & python -B "$PSScriptRoot\verify.py" --offline "$offline\stdout.txt"
    if($LASTEXITCODE){throw 'Standalone CLR receipt failed'}
    $hostSources=@('src\OpenVrPoseHost.cs','src\TrackingMath.cs','src\CameraOffset.cs',"$PSScriptRoot\OfflineOwner.cs")
    & $csc /nologo /warnaserror /target:library "/out:$offline\Owner.dll" @hostSources
    if($LASTEXITCODE){throw 'Separate host build failed'}
    & $csc /nologo /warnaserror /platform:x64 "/reference:$offline\Owner.dll" "/reference:$sdk" "/out:$offline\ExternalClient.exe" 'sdk\examples\OpenVrPoseRegistration.cs' "$PSScriptRoot\ExternalClient.cs"
    if($LASTEXITCODE){throw 'External consumer build failed'}
    $external=Start-Process -FilePath "$offline\ExternalClient.exe" -WorkingDirectory $offline -WindowStyle Hidden -PassThru -RedirectStandardOutput "$offline\client.txt" -RedirectStandardError "$offline\client-error.txt"
    $null=$external.Handle
    if(!$external.WaitForExit(15000)){$external.Kill();throw 'External client timeout'}
    $external.WaitForExit()
    if($external.ExitCode -ne 0){Get-Content "$offline\client-error.txt";throw "External client exit $($external.ExitCode)"}
    Get-Content "$offline\client.txt"
    if(!$RunPlayer){return}
    if(Get-Process Unity,PoseProbe,Firewatch,OuterWilds,vrserver,vrmonitor -ErrorAction SilentlyContinue){throw 'Runtime busy'}
    New-Item -ItemType Directory -Path $logs |Out-Null
    Write-Output $logs
    Copy-Item "$offline\*.txt" $logs
    '{"dependencies":{"com.unity.modules.physics":"1.0.0"}}'|Set-Content -Encoding ASCII "$project\Packages\manifest.json"
    'm_EditorVersion: 2019.4.31f1'|Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
    Copy-Item -LiteralPath $shared -Destination $assets
    Copy-Item -LiteralPath $sdk,"$PSScriptRoot\PoseProbe.cs" -Destination $assets
    Copy-Item -LiteralPath "$PSScriptRoot\BuildPose.cs" -Destination "$assets\Editor"
    $start=$timer.ElapsedMilliseconds
    $code=Invoke-PoseProcess $Editor @('-batchmode','-quit','-projectPath',('"' + $project + '"'),
        '-executeMethod','BuildPose.Build') "$logs\editor.log" 240
    if($code -ne 0){throw "Build failed $code. See $logs"}
    $built=$timer.ElapsedMilliseconds
    Copy-Item -LiteralPath "$offline\UnityVRRenderBridge.dll","$offline\openvr_api.dll" -Destination $player
    $managed="$player\PoseProbe_Data\Managed"
    $files=@((Get-ChildItem $assets -Recurse -Filter '*.cs').FullName)+@("$player\PoseProbe.exe",
        "$player\UnityVRRenderBridge.dll","$player\openvr_api.dll","$managed\Assembly-CSharp.dll","$managed\UGEVR.Pose.dll")
    $hashes=@{}
    foreach($file in $files){$hashes[(Split-Path $file -Leaf)]=(Get-FileHash -LiteralPath $file).Hash}
    $hashes['input-sdk']=(Get-FileHash $sdk).Hash
    $hashes|ConvertTo-Json|Set-Content -Encoding ASCII "$logs\hashes.json"
    $code=Invoke-PoseProcess "$player\PoseProbe.exe" @('-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480') "$logs\player.log" 60
    @{exit=$code;buildMs=$built-$start;playerMs=$timer.ElapsedMilliseconds-$built} | ConvertTo-Json | Set-Content -Encoding ASCII "$logs\run.json"
    & python -B "$PSScriptRoot\verify.py" $logs
    if($LASTEXITCODE -or $code -ne 0){throw "Pose check failed. See $logs"}
} finally {
    $env:INCLUDE=$envInclude
    $env:LIB=$envLib
    Pop-Location
    if((Test-Path -LiteralPath $project) -and (Resolve-Path -LiteralPath $project).ProviderPath -eq $project -and
        (Split-Path $project -Parent) -eq (Join-Path $repo 'build')){
        Remove-Item -LiteralPath $project -Recurse -Force
    }
}
