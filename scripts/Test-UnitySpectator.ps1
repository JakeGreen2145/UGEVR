param(
    [string]$Editor='C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$RunPlayer
)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$source=Join-Path $repo 'diagnostics\UnitySpectator'
$Editor=(Resolve-Path -LiteralPath $Editor).ProviderPath
$managed=Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
$run='unity-spectator-'+[guid]::NewGuid().ToString('N')
$project=Join-Path $repo "build\$run"
$logs=Join-Path $repo "evidence\$run"
$files=@("$repo\src\SpectatorOutput.cs","$source\SpectatorProbe.cs")
if(Test-Path "$repo\src\SpectatorSettings.cs"){$files+="$repo\src\SpectatorSettings.cs"}
$builder="$source\BuildSpectator.cs"
$refs=@("$managed\UnityEditor.dll","$managed\UnityEngine\UnityEngine.CoreModule.dll",
    "$managed\UnityEngine\UnityEngine.PhysicsModule.dll","$managed\UnityEngine\UnityEngine.dll") |
    ForEach-Object { "/reference:$_" }
$out=Join-Path ([IO.Path]::GetTempPath()) "$run.dll"
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /warnaserror "/out:$out" @refs @files $builder
    if($LASTEXITCODE){throw 'Reference compilation failed'}
} finally {if(Test-Path -LiteralPath $out){Remove-Item -LiteralPath $out}}
& python -B "$source\verify.py" --self-test
if($LASTEXITCODE){throw 'Verifier controls failed'}
if(!$RunPlayer){return}

function Invoke-SpectatorProcess($file,$options,$log,$seconds) {
    $p=Start-Process -FilePath $file -WorkingDirectory $project -WindowStyle Hidden -PassThru -ArgumentList (
        $options + @('-logFile',('"' + $log + '"')))
    if(!$p.WaitForExit($seconds*1000)){
        $p.Kill()
        [void]$p.WaitForExit(5000)
        throw "Timed out. See $log"
    }
    return $p.ExitCode
}
if(Get-Process Unity,SpectatorProbe,Firewatch,OuterWilds,vrserver,vrmonitor -ErrorAction SilentlyContinue){throw 'Runtime busy'}
New-Item -ItemType Directory -Path $logs,$project | Out-Null
Write-Output $logs
$assets=Join-Path $project 'Assets'
New-Item -ItemType Directory -Path "$assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
'{"dependencies":{"com.unity.modules.physics":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
Copy-Item -LiteralPath $files -Destination $assets
Copy-Item -LiteralPath $builder -Destination "$assets\Editor"
$timer=[Diagnostics.Stopwatch]::StartNew()
$code=Invoke-SpectatorProcess $Editor @('-batchmode','-quit','-projectPath',('"' + $project + '"'),
    '-executeMethod','BuildSpectator.Build') "$logs\editor.log" 240
if($code -ne 0){throw "Build failed $code. See $logs"}
$built=$timer.ElapsedMilliseconds
$exe="$project\Player\SpectatorProbe.exe"
$assembly="$project\Player\SpectatorProbe_Data\Managed\Assembly-CSharp.dll"
Get-FileHash -LiteralPath (@((Get-ChildItem $assets -Recurse -Filter '*.cs').FullName)+@($exe,$assembly)) |
    Select-Object Path,Hash | ConvertTo-Json | Set-Content -Encoding UTF8 "$logs\hashes.json"
$code=Invoke-SpectatorProcess $exe @('-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480') "$logs\player.log" 60
@{exit=$code;buildMs=$built;playerMs=$timer.ElapsedMilliseconds-$built} | ConvertTo-Json | Set-Content -Encoding ASCII "$logs\run.json"
& python -B "$source\verify.py" $logs --project $project
if($LASTEXITCODE -or $code -ne 0){throw "Player or readback failed. See $logs"}
if((Resolve-Path -LiteralPath $project).ProviderPath -eq $project -and
    (Split-Path $project -Parent) -eq (Join-Path $repo 'build')){
    Remove-Item -LiteralPath $project -Recurse -Force
}
