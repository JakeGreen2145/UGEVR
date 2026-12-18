# Only the exclusive runtime worker may select -RunPlayer.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$RunPlayer
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$source = Join-Path $repo 'diagnostics\UnityOpenXR'
$Editor = (Resolve-Path -LiteralPath $Editor).ProviderPath
$managed = Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
$run = 'unity-openxr-' + [guid]::NewGuid().ToString('N')
$project = Join-Path $repo "build\$run"
$logs = Join-Path $repo "evidence\$run"
$player = Join-Path $project 'Player'
$canRemove = $true

function Invoke-ProbeProcess($file, $options, $log, $seconds) {
    $process = Start-Process -FilePath $file -WorkingDirectory $project -WindowStyle Hidden -PassThru -ArgumentList (
        $options + @('-logFile', ('"' + $log + '"')))
    if (!$process.WaitForExit($seconds * 1000)) {
        $script:canRemove = $false
        $process.Kill()
        [void]$process.WaitForExit(5000)
        throw "Probe timed out. Retained $project and $log"
    }
    if ($process.ExitCode -ne 0) { throw "Probe exit $($process.ExitCode). See $log" }
}

if (!$RunPlayer) {
    $refs = @("$managed\UnityEditor.dll", "$managed\UnityEngine\UnityEngine.CoreModule.dll",
        "$managed\UnityEngine\UnityEngine.PhysicsModule.dll", "$managed\UnityEngine\UnityEngine.dll") |
        ForEach-Object { "/reference:$_" }
    $out = Join-Path ([IO.Path]::GetTempPath()) "$run.dll"
    try {
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /warnaserror "/out:$out" @refs "$source\OpenXRProbe.cs" "$source\BuildOpenXRProbe.cs"
        if ($LASTEXITCODE) { throw 'Probe reference compilation failed' }
        Write-Output 'Editor and player references compiled. No Unity execution.'
    } finally {
        if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out }
    }
    return
}

$loaderBuilder = (Resolve-Path -LiteralPath "$PSScriptRoot\Build-OpenXRProbeLoader.ps1").ProviderPath
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1"
New-Item -ItemType Directory -Path $logs,$project | Out-Null
try {
    $assets = Join-Path $project 'Assets'
    New-Item -ItemType Directory -Path "$assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
    '{"dependencies":{"com.unity.modules.physics":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
    'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
    Copy-Item -LiteralPath "$source\OpenXRProbe.cs" -Destination $assets
    Copy-Item -LiteralPath "$source\BuildOpenXRProbe.cs" -Destination "$assets\Editor"
    & $loaderBuilder -OutputDirectory "$project\loader"
    & "$PSScriptRoot\Build-OpenXRD3D11Host.ps1" -Tools $tools -OutputDirectory "$project\host"
    Invoke-ProbeProcess $Editor @('-batchmode','-quit','-projectPath',('"' + $project + '"'),
        '-executeMethod','BuildOpenXRProbe.Build') "$logs\editor.log" 240

    & dotnet build "$repo\src\UnityVRInjector.csproj" -c Release -t:Rebuild "-p:GameManaged=$player\Probe_Data\Managed" -o "$project\managed"
    if ($LASTEXITCODE) { throw 'Managed injector build failed' }
    $binaries = @("$project\loader\openxr_loader.dll","$project\host\UGEVR.OpenXR.dll","$project\managed\UnityVRInjector.dll")
    $hashes = [ordered]@{}
    foreach ($binary in $binaries) {
        $name = Split-Path $binary -Leaf
        $target = Join-Path $player $name
        [IO.File]::Copy($binary, $target, $false)
        $hashes[$name] = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    }
    $log = "$logs\player.log"
    Invoke-ProbeProcess "$player\Probe.exe" @('-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480') $log 90
    if (Select-String -LiteralPath $log -Quiet -Pattern '^OPENXR_PROBE_FAILED|^\S*Exception:|^Shader error') {
        throw "Player or shader error. See $log"
    }
    $lines = @(Select-String -LiteralPath $log -Pattern '^OPENXR_PROBE_OK pairs=([0-9]+) time=([0-9]+) passes=([0-9]+)\s*$')
    if ($lines.Count -ne 1) { throw "Expected one completed probe. See $log" }
    $fields = $lines[0].Matches[0].Groups
    $pairs = [uint64]$fields[1].Value
    $time = [uint64]$fields[2].Value
    $passes = [int]$fields[3].Value
    if ($pairs -lt 2 -or $pairs -gt $passes -or !$time -or $passes -gt 360) { throw 'Invalid projection counts' }
    $receipt = [ordered]@{run=$run; evidence='controlled-unity-scripted-openxr'; binaries=$hashes;
        pairs=$pairs; lastDisplayTime=$time; passes=$passes; drained=$true} | ConvertTo-Json -Depth 4
    $receipt | Set-Content -Encoding ASCII "$logs\result.json"
    $receipt
} finally {
    if ($canRemove -and (Resolve-Path -LiteralPath $project).ProviderPath -eq $project -and
        (Split-Path $project -Parent) -eq (Join-Path $repo 'build')) {
        Remove-Item -LiteralPath $project -Recurse -Force
    }
}
