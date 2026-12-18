# Build an isolated player without opening or modifying a user's Unity project.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [string]$Injector = "$PSScriptRoot\..\src\bin\Release\net35\UnityVRInjector.dll"
)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot\..").ProviderPath
$Editor=(Resolve-Path -LiteralPath $Editor).ProviderPath
$Injector=(Resolve-Path -LiteralPath $Injector).ProviderPath
$run='unity-stack-'+[guid]::NewGuid().ToString('N')
$project=Join-Path $repo "build\$run"
$logs=Join-Path $repo "evidence\$run"
$timer=[Diagnostics.Stopwatch]::StartNew()
function Invoke-StackProcess($file,$options,$log,$timeout) {
    $p=Start-Process -FilePath $file -ArgumentList ($options + @('-logFile',('"' + $log + '"'))) -WorkingDirectory $project -WindowStyle Hidden -PassThru
    if(!$p.WaitForExit($timeout*1000)){
        $p.Kill()
        $p.WaitForExit()
        throw "Timed out after $timeout seconds. See $log"
    }
    if($p.ExitCode -ne 0){throw "Exit $($p.ExitCode). See $log"}
}
New-Item -ItemType Directory -Path $logs,$project | Out-Null
try {
    New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
    '{"dependencies":{"com.unity.modules.physics":"1.0.0","com.unity.modules.jsonserialize":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
    'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
    Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\BuildStackPlayer.cs" -Destination "$project\Assets\Editor"
    Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\StackProbe.cs" -Destination "$project\Assets"
    Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\StackCalibration.cs" -Destination "$project\Assets"
    Invoke-StackProcess $Editor @('-batchmode','-quit','-projectPath',('"' + $project + '"'),'-executeMethod','BuildStackPlayer.Build') "$logs\editor.log" 240
    Copy-Item -LiteralPath $Injector -Destination "$project\Player\UnityVRInjector.dll"
    $digest=(Get-FileHash -LiteralPath "$project\Player\UnityVRInjector.dll").Hash
    $buildMs=$timer.ElapsedMilliseconds
    Invoke-StackProcess "$project\Player\Stack.exe" @('-batchmode','-force-d3d11') "$logs\player.log" 60
    if(Select-String -LiteralPath "$logs\player.log" -Quiet -Pattern '^STACK_FAILURE|^\S*Exception:|^Shader error'){
        throw "Player reported a runtime or shader error. See $logs"
    }
    $lines=@(Select-String -LiteralPath "$logs\player.log" -Pattern '^STACK_RESULT (.+)$')
    if($lines.Count -ne 1){throw "Missing or duplicate player result in $logs"}
    $result=$lines[0].Matches[0].Groups[1].Value | ConvertFrom-Json
    if($result.pairs -ne 6 -or $result.ticks -ne 6 -or $result.cantedEyes -ne 6 -or $result.faultRestored -ne $true -or
       $result.edgeCulled -ne $true -or $null -eq $result.maxPixelError -or $result.maxPixelError -gt .51){
        throw "Invalid player result in $logs"
    }
    $report=[ordered]@{run=$run; injectorSha256=$digest; buildMs=$buildMs; playerMs=($timer.ElapsedMilliseconds-$buildMs); result=$result}
    $json=$report | ConvertTo-Json -Compress
    $json | Set-Content -Encoding ASCII "$logs\result.json"
    $json
}
finally {
    $resolved=(Resolve-Path -LiteralPath $project).ProviderPath
    if($resolved -ne $project -or (Split-Path $resolved -Parent) -ne (Join-Path $repo 'build')){throw 'Unexpected project path'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
