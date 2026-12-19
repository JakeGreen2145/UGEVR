param(
    [string]$Editor='C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$RunPlayer,
    [string]$ReviewedCommit
)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot\..\..").ProviderPath
$Editor=(Resolve-Path -LiteralPath $Editor).ProviderPath
$data=Join-Path (Split-Path $Editor -Parent) 'Data'
$run='lua-'+[guid]::NewGuid().ToString('N')
$project="$repo\build\$run"
$logs="$repo\evidence\$run"
$offline="$project\offline"
$assets="$project\Assets"
$player="$project\Player"
$tools=& "$repo\scripts\Resolve-BuildTools.ps1"
$oldPath=$env:PATH
$oldInclude=$env:INCLUDE
$oldLib=$env:LIB

function Assert-LuaRun {
    if ($ReviewedCommit -cnotmatch '^[a-f0-9]{40}$' -or (git rev-parse HEAD) -cne $ReviewedCommit) {
        throw 'Run only at the reviewed commit.'
    }
    $dirty=git status --porcelain
    if ($LASTEXITCODE -or $dirty) { throw 'Expected clean reviewed worktree.' }
    if (Get-Process Unity,LuaProbe,PoseProbe,Firewatch,OuterWilds,vrserver,vrmonitor -ErrorAction SilentlyContinue) {
        throw 'Runtime busy.'
    }
}

function Invoke-LuaProcess($file,$options,$log,$seconds) {
    $process=Start-Process -WindowStyle Hidden -FilePath $file -WorkingDirectory $project -PassThru -ArgumentList (
        $options + @('-batchmode','-nographics','-logFile',('"' + $log + '"')))
    $null=$process.Handle
    if (!$process.WaitForExit($seconds*1000)) {
        $process.Kill()
        [void]$process.WaitForExit(5000)
        throw "Timed out. See $log"
    }
    return $process.ExitCode
}

Push-Location $repo
try {
    if ($RunPlayer) { Assert-LuaRun }
    New-Item -ItemType Directory -Path $offline,"$assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
    $env:INCLUDE=$tools.Include
    $env:LIB=$tools.Lib
    $env:PATH=(Split-Path $tools.Compiler -Parent)+';'+$oldPath
    & "$repo\sdk\lua\build.ps1"
    Copy-Item 'build\LuaPose\UGEVRLuaPose.dll','vendor\openvr_api.dll','sdk\lua\adjusted-height.lua' $offline
    & $tools.Compiler /nologo /LD /EHs /std:c++17 /MD /O2 /Isdk\include /Isdk\host 'src\RenderBridge.cpp' 'src\OpenVrPoseHost.cpp' 'sdk\host\PosePublisher.cpp' 'vendor\openvr_api.lib' "/Fe$offline\UnityVRRenderBridge.dll" "/Fo$offline/" /link /MACHINE:X64 /Brepro
    if ($LASTEXITCODE) { throw 'Shipping bridge build failed' }
    & dotnet build "$PSScriptRoot\LuaConsumer.csproj" -c Release -p:Platform=x64 -p:NuGetAudit=false -v:q
    if ($LASTEXITCODE) { throw 'Consumer compile failed' }
    $managed=@('LuaConsumer.dll','Host.dll','UGEVR.Pose.dll')
    $native=@('openvr_api.dll','UnityVRRenderBridge.dll','UGEVRLuaPose.dll','adjusted-height.lua')
    $refs=foreach ($name in $managed) {
        Copy-Item "$PSScriptRoot\bin\x64\Release\net35\$name" $offline
        "/reference:$offline\$name"
    }
    $unityRefs=@("$data\Managed\UnityEditor.dll","$data\Managed\UnityEngine\UnityEngine.CoreModule.dll",
        "$data\Managed\UnityEngine\UnityEngine.PhysicsModule.dll","$data\Managed\UnityEngine\UnityEngine.dll") |
        ForEach-Object { "/reference:$_" }
    $csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /warnaserror /platform:x64 /target:library "/out:$offline\check.dll" @refs @unityRefs "$PSScriptRoot\LuaScenario.cs" "$PSScriptRoot\LuaProbe.cs" "$PSScriptRoot\BuildLuaProbe.cs"
    if ($LASTEXITCODE) { throw 'Unity reference compilation failed' }
    & $csc /nologo /warnaserror /platform:x64 /define:OFFLINE "/out:$offline\check.exe" @refs "$PSScriptRoot\LuaScenario.cs"
    if ($LASTEXITCODE) { throw 'Offline compile failed' }
    $check=Start-Process -FilePath "$offline\check.exe" -WorkingDirectory $offline -WindowStyle Hidden -PassThru -RedirectStandardOutput "$offline\stdout.txt" -RedirectStandardError "$offline\stderr.txt"
    $null=$check.Handle
    if (!$check.WaitForExit(20000)) { $check.Kill(); throw 'Offline timeout' }
    $check.WaitForExit()
    Get-Content "$offline\stdout.txt","$offline\stderr.txt"
    if ($check.ExitCode -ne 0) { throw 'Offline scenario failed' }
    $hashes=@{}
    foreach ($name in $managed+$native) { $hashes[$name]=(Get-FileHash "$offline\$name").Hash }
    $hashes | ConvertTo-Json | Set-Content -Encoding ASCII "$offline\inputs.json"
    & python -B "$PSScriptRoot\verify.py" --offline $offline
    if ($LASTEXITCODE) { throw 'Offline receipt failed' }
    if (!$RunPlayer) { return }

    New-Item -ItemType Directory -Path $logs | Out-Null
    Write-Output $logs
    Copy-Item "$offline\*.txt","$offline\inputs.json" $logs
    '{"dependencies":{"com.unity.modules.physics":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
    'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
    foreach ($name in $managed) { Copy-Item "$offline\$name" $assets }
    Copy-Item "$PSScriptRoot\LuaScenario.cs","$PSScriptRoot\LuaProbe.cs" $assets
    Copy-Item "$PSScriptRoot\BuildLuaProbe.cs" "$assets\Editor"
    Assert-LuaRun
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $editorExit=Invoke-LuaProcess $Editor @('-quit','-projectPath',('"' + $project + '"'),
        '-executeMethod','BuildLuaProbe.Build') "$logs\editor.log" 240
    if ($editorExit -ne 0) { throw "Editor failed $editorExit. See $logs" }
    $built=$timer.ElapsedMilliseconds
    foreach ($name in $native) { Copy-Item "$offline\$name" $player }
    $output=@{}
    foreach ($name in $managed+$native) {
        $folder=if ($name -in $managed) { "$player\LuaProbe_Data\Managed" } else { $player }
        $output[$name]=(Get-FileHash "$folder\$name").Hash
        if ($output[$name] -ne $hashes[$name]) { throw "Changed player dependency $name" }
    }
    foreach ($file in @("$player\LuaProbe.exe","$player\LuaProbe_Data\Managed\Assembly-CSharp.dll",
                        "$assets\LuaScenario.cs","$assets\LuaProbe.cs","$assets\Editor\BuildLuaProbe.cs")) {
        $output[(Split-Path $file -Leaf)]=(Get-FileHash $file).Hash
    }
    $output | ConvertTo-Json | Set-Content -Encoding ASCII "$logs\hashes.json"
    Assert-LuaRun
    $code=Invoke-LuaProcess "$player\LuaProbe.exe" @() "$logs\player.log" 60
    @{commit=$ReviewedCommit;editorExit=$editorExit;exit=$code;buildMs=$built;playerMs=$timer.ElapsedMilliseconds-$built} |
        ConvertTo-Json | Set-Content -Encoding ASCII "$logs\run.json"
    & python -B "$PSScriptRoot\verify.py" $logs $ReviewedCommit
    if ($LASTEXITCODE -or $code -ne 0) { throw "Player receipt failed. See $logs" }
} finally {
    $env:PATH=$oldPath
    $env:INCLUDE=$oldInclude
    $env:LIB=$oldLib
    Pop-Location
    if ((Test-Path -LiteralPath $project) -and (Resolve-Path -LiteralPath $project).ProviderPath -eq $project -and
        (Split-Path $project -Parent) -eq (Join-Path $repo 'build')) {
        Remove-Item -LiteralPath $project -Recurse -Force
    }
}
