param([string]$Managed = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed')
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\..\UnityMonoDial\Test.ps1" -UnityManaged "$Managed\UnityEngine"
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$out = (New-Item -ItemType Directory -Path "$repo\build\MonoDialPlayer\$([Guid]::NewGuid().ToString('N'))").FullName
& "$PSScriptRoot\Stage.ps1" -Destination "$out\Project"
$assets = "$out\Project\Assets"
$player = (Get-ChildItem -LiteralPath $assets -Filter '*.cs').FullName
$refs = @("/reference:$Managed\UnityEngine\UnityEngine.dll","/reference:$Managed\UnityEngine\UnityEngine.CoreModule.dll")
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /warnaserror /target:library /define:ENABLE_MONO "/out:$out\Assembly-CSharp.dll" @refs @player
if ($LASTEXITCODE) { throw 'Player reference compile failed' }
& $csc /nologo /warnaserror /target:library /define:UNITY_EDITOR "/out:$out\EditorCheck.dll" @refs "/reference:$Managed\UnityEditor.dll" @player "$assets\Editor\BuildMonoDial.cs"
if ($LASTEXITCODE) { throw 'Editor reference compile failed' }
Write-Host 'REFERENCE ONLY Mono driver and editor compiled.'
foreach ($mode in 'ENABLE_MONO','ENABLE_IL2CPP','UNITY_EDITOR') {
    $driver = "$out\$mode.exe"
    & $csc /nologo /warnaserror "/define:$mode" "/out:$driver" "$assets\MonoDialPlayer.cs" "$PSScriptRoot\DriverChecks.cs"
    if ($LASTEXITCODE) { throw 'Stand-in compile failed' }
    if ($mode -eq 'ENABLE_MONO') {
        foreach ($case in 'pass','missing','early','fault','cancel') {
            & $driver $case -ugevrMonoDialProbe
            if ($LASTEXITCODE) { throw "Driver control failed: $case" }
        }
        & $driver off
        if ($LASTEXITCODE) { throw 'Default activated driver' }
        & $driver off -ugevrMonoDialProbe -ugevrMonoDialProbe
        if ($LASTEXITCODE) { throw 'Duplicate opt-in accepted' }
    } else {
        & $driver off -ugevrMonoDialProbe
        if ($LASTEXITCODE) { throw "Driver activated in $mode" }
    }
}
Write-Host 'SIMULATED opt-in and driver cleanup passed.'
& python -B "$PSScriptRoot\test_verify.py"
if ($LASTEXITCODE) { throw 'Mono replay controls failed' }
Write-Host 'Mono dial replay controls passed.'
