# Offline reference build and isolated project staging only. Never starts Unity.
param([string]$Editor='C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe')
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..").ProviderPath
$project=Join-Path $root ('build\ugui-pointer-'+[guid]::NewGuid().ToString('N'))
$data=Join-Path (Split-Path $Editor -Parent) 'Data'
$managed="$data\Managed"
$unity="$managed\UnityEngine"
$ui="$data\Resources\PackageManager\ProjectTemplates\libcache\com.unity.template.3d-4.2.8\ScriptAssemblies\UnityEngine.UI.dll"
$mono="$data\MonoBleedingEdge\lib\mono\4.7.1-api"
$refs=@("$mono\mscorlib.dll","$mono\System.dll","$mono\System.Core.dll","$managed\UnityEditor.dll","$unity\UnityEngine.dll","$unity\UnityEngine.CoreModule.dll",
    "$unity\UnityEngine.UIModule.dll","$unity\UnityEngine.TextRenderingModule.dll","$mono\Facades\netstandard.dll",$ui)
New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
$files=@("$root\src\CameraOffset.cs","$root\src\TrackingMath.cs","$root\src\EyeProjection.cs","$root\src\OverlayPanelGeometry.cs",
    "$root\adapters\UguiPointer\PanelHitMap.cs","$root\adapters\UguiPointer\SyntheticUguiPointer.cs",
    "$root\adapters\UguiPointer\CylindricalPanelHitMap.cs",
    "$root\adapters\UguiPointer\SyntheticUguiNavigation.cs",
    "$root\adapters\UguiPointer\SyntheticUguiText.cs",
    "$PSScriptRoot\PointerGame.cs","$PSScriptRoot\CellTrace.cs","$PSScriptRoot\SentinelModule.cs")
$builder="$PSScriptRoot\BuildPointerGame.cs"
$options=@($refs | ForEach-Object { "/reference:$_" })
# Use the selected Unity editor's compiler and its C# language level.
$compiler="$data\Tools\Roslyn\csc.exe"
& $compiler /nologo /noconfig /nostdlib /langversion:7.3 /target:library /warnaserror "/out:$project\ReferenceCheck.dll" @options @files $builder
if ($LASTEXITCODE) { throw 'Unity and uGUI reference compilation failed.' }
Copy-Item -LiteralPath $files -Destination "$project\Assets"
Copy-Item -LiteralPath $builder -Destination "$project\Assets\Editor"
'{"dependencies":{"com.unity.ugui":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
Get-FileHash -LiteralPath ($files + $builder + $refs + $compiler) | Select-Object Path,Hash | ConvertTo-Json | Set-Content "$project\inputs.json" -Encoding UTF8
Write-Output $project
