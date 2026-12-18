# Build an isolated player without opening or modifying a user's Unity project.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [string]$Injector = "$PSScriptRoot\..\src\bin\Release\net35\UnityVRInjector.dll",
    [string]$Package,
    [switch]$Universal,
    [switch]$UniversalOverlay,
    [switch]$HighDefinition
)
$ErrorActionPreference='Stop'
if($UniversalOverlay){$Universal=$true}
if($HighDefinition -and $Universal){throw 'Choose one render pipeline'}
$repo=(Resolve-Path "$PSScriptRoot\..").ProviderPath
$Editor=(Resolve-Path -LiteralPath $Editor).ProviderPath
if($Package){
    if($PSBoundParameters.ContainsKey('Injector')){throw 'Select either a package or an injector DLL'}
    $Package=(Resolve-Path -LiteralPath $Package).ProviderPath
} else { $Injector=(Resolve-Path -LiteralPath $Injector).ProviderPath }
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
$safeToRemove=$true
New-Item -ItemType Directory -Path $logs,$project | Out-Null
try {
    New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
    $dependencies=@{'com.unity.modules.physics'='1.0.0';'com.unity.modules.jsonserialize'='1.0.0'}
    $builder='BuildStackPlayer.Build'
    $buildTimeout=240
    if($HighDefinition){
        $dependencies['com.unity.render-pipelines.high-definition']='7.7.1'
        $dependencies['com.unity.ugui']='1.0.0'
        $dependencies['com.unity.modules.imgui']='1.0.0'
        $builder='HighDefinitionStackBuild.Build'
        $buildTimeout=600
        Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\TemporalProbe.cs" -Destination "$project\Assets"
        Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\HighDefinitionStackBuild.cs" -Destination "$project\Assets\Editor"
    }
    if($Universal){
        $dependencies['com.unity.render-pipelines.universal']='7.7.1'
        $builder='UniversalStackBuild.Build'
        Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\UniversalStackBuild.cs" -Destination "$project\Assets\Editor"
    }
    if($Package){
        foreach($module in 'imageconversion','imgui','vr','xr'){$dependencies["com.unity.modules.$module"]='1.0.0'}
        $dependencies['com.unity.ugui']='1.0.0'
    }
    @{dependencies=$dependencies} | ConvertTo-Json -Compress | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
    'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
    Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\BuildStackPlayer.cs" -Destination "$project\Assets\Editor"
    Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\StackProbe.cs" -Destination "$project\Assets"
    Copy-Item -LiteralPath "$repo\diagnostics\UnityCameraStack\StackCalibration.cs" -Destination "$project\Assets"
    Invoke-StackProcess $Editor @('-batchmode','-quit','-projectPath',('"' + $project + '"'),'-executeMethod',$builder) "$logs\editor.log" $buildTimeout
    if($Package){
        $buildMs=$timer.ElapsedMilliseconds
        $safeToRemove=$false
        try {
            $options=@()
            if($HighDefinition){$options+='-HighDefinition'} elseif($UniversalOverlay){$options+='-UniversalOverlay'} elseif($Universal){$options+='-Universal'}
            & powershell.exe -NoProfile -File "$PSScriptRoot\Invoke-InjectedStack.ps1" -Run $run -Package $Package @options
            if($LASTEXITCODE){throw "Stack integration failed. See $logs"}
            $report=Get-Content -LiteralPath "$logs\result.json" -Raw | ConvertFrom-Json
            $report | Add-Member buildMs $buildMs
            $report | Add-Member totalMs $timer.ElapsedMilliseconds
            $shutdown=Get-Content -LiteralPath "$logs\shutdown.json" -Raw | ConvertFrom-Json
            if(!$shutdown.GracefulExit){throw 'Missing isolated shutdown confirmation'}
            $report | Add-Member runtimeStopped $true
            $json=$report | ConvertTo-Json -Compress -Depth 5
            $json | Set-Content -Encoding ASCII "$logs\result.json"
            $json
        } finally {
            $safeToRemove=Test-Path -LiteralPath "$logs\restored"
        }
        return
    }
    Copy-Item -LiteralPath $Injector -Destination "$project\Player\UnityVRInjector.dll"
    $digest=(Get-FileHash -LiteralPath "$project\Player\UnityVRInjector.dll").Hash
    $buildMs=$timer.ElapsedMilliseconds
    $playerOptions=@('-batchmode','-force-d3d11')
    if($UniversalOverlay){$playerOptions+='-stack-overlay'}
    Invoke-StackProcess "$project\Player\Stack.exe" $playerOptions "$logs\player.log" 60
    if(Select-String -LiteralPath "$logs\player.log" -Quiet -Pattern '^STACK_FAILURE|^\S*Exception:|^Shader error'){
        throw "Player reported a runtime or shader error. See $logs"
    }
    $lines=@(Select-String -LiteralPath "$logs\player.log" -Pattern '^STACK_RESULT (.+)$')
    if($lines.Count -ne 1){throw "Missing or duplicate player result in $logs"}
    $result=$lines[0].Matches[0].Groups[1].Value | ConvertFrom-Json
    $temporalPairs=if($HighDefinition){16}else{0}
    if($result.pairs -ne (6+$temporalPairs) -or $result.ticks -ne $result.pairs -or $result.cantedEyes -ne 6 -or
       $result.temporalPairs -ne $temporalPairs -or ($HighDefinition -and ($null -eq $result.maxTemporalError -or $result.maxTemporalError -gt 1.5)) -or
       $result.overlay -ne $UniversalOverlay.IsPresent -or $result.universal -ne $Universal.IsPresent -or
       $result.highDefinition -ne $HighDefinition.IsPresent -or !$result.faultRestored -or
       (!$Universal -and !$HighDefinition -and !$result.edgeCulled) -or
       $null -eq $result.maxPixelError -or $result.maxPixelError -gt .51){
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
    if($safeToRemove){Remove-Item -LiteralPath $resolved -Recurse -Force}
}
