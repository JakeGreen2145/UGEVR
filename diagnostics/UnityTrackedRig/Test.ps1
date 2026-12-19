# Offline only. Resolve the x64 compiler for the SDK example without a developer prompt.
param([string]$Managed = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$example = "$repo\sdk\examples\UnityTrackedRig"
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$oldPath = $env:PATH
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$oldSharedCompilation = $env:UseSharedCompilation
try {
    $env:PATH = (Split-Path -Parent $tools.Compiler) + ';' + $oldPath
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $env:UseSharedCompilation = 'false'
    & "$example\Test.ps1" -UnityManaged "$Managed\UnityEngine"
} finally {
    $env:PATH = $oldPath
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    $env:UseSharedCompilation = $oldSharedCompilation
}
$out = (New-Item -ItemType Directory -Path "$repo\build\RigChecks\$([Guid]::NewGuid().ToString('N'))").FullName
& "$PSScriptRoot\Stage.ps1" -Destination "$out\Project" -PoseDirectory "$example\bin\Release\net35"
$assets = "$out\Project\Assets"
$player = (Get-ChildItem -LiteralPath $assets -Filter '*.cs').FullName
$refs = @("/reference:$Managed\UnityEngine\UnityEngine.dll","/reference:$Managed\UnityEngine\UnityEngine.CoreModule.dll",
          "/reference:$assets\Plugins\UGEVR.Pose.dll")
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /warnaserror /target:library /define:ENABLE_MONO "/out:$out\Assembly-CSharp.dll" @refs @player
if ($LASTEXITCODE) { throw 'Player reference compile failed' }
& $csc /nologo /warnaserror /target:library /define:UNITY_EDITOR "/out:$out\EditorCheck.dll" @refs "/reference:$Managed\UnityEditor.dll" @player "$assets\Editor\BuildRig.cs"
if ($LASTEXITCODE) { throw 'Editor reference compile failed' }
Write-Host 'REFERENCE ONLY rig driver and editor compiled.'
& python -B "$PSScriptRoot\test_verify.py"
if ($LASTEXITCODE) { throw 'Rig replay controls failed' }
Write-Host 'Rig replay controls passed.'
