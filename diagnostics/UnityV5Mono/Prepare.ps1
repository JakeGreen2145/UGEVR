# Offline only. Stage a fresh linear project, production overlay and a separate test loader.
param([Parameter(Mandatory)][string]$Root,
      [switch]$Optics,
      [switch]$Upright,
      [switch]$Resize,
      [switch]$TargetLoss,
      [switch]$SessionReset,
      [ValidateSet('0.75','1.25')][string]$EyeScale,
      [switch]$MSAA4x,
      [switch]$MSAA4xRecovery,
      [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
if ([int]$Upright.IsPresent + [int]$Optics.IsPresent + [int][bool]$EyeScale + [int]$Resize.IsPresent + [int]$TargetLoss.IsPresent + [int]$SessionReset.IsPresent + [int]$MSAA4x.IsPresent + [int]$MSAA4xRecovery.IsPresent -gt 1) {
    throw 'Select only one fixture profile'
}
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dir = (New-Item -ItemType Directory -Path $Root).FullName
$project = "$dir\Project"
$null = New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings","$dir\Scripted"
Copy-Item "$PSScriptRoot\V5PlayerProbe.cs" "$project\Assets"
if ($MSAA4x -or $MSAA4xRecovery) { Copy-Item "$PSScriptRoot\Resolve4x.shader" "$project\Assets" }
Copy-Item "$PSScriptRoot\BuildV5Player.cs" "$project\Assets\Editor"
'{"dependencies":{}}' | Set-Content -Encoding ascii "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ascii "$project\ProjectSettings\ProjectVersion.txt"
$managed = Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /warnaserror "/out:$dir\References.dll" `
    "/r:$managed\UnityEditor.dll" "/r:$managed\UnityEngine\UnityEngine.CoreModule.dll" "/r:$managed\UnityEngine\UnityEngine.dll" `
    "$project\Assets\V5PlayerProbe.cs" "$project\Assets\Editor\BuildV5Player.cs"
if ($LASTEXITCODE) { throw 'Managed references failed' }
& "$repo\scripts\Package-V5Mono.ps1" -Editor $Editor -DataFolder V5Mono_Data -Destination "$dir\Overlay"
& "$PSScriptRoot\Check.ps1" -Root "$dir\Tests" -Plugin "$dir\Overlay\V5Mono_Data\Plugins\x86_64\UgevrV5Transport.dll" -Editor $Editor
Copy-Item "$dir\Tests\openxr_loader.dll" "$dir\Scripted"
$files = [ordered]@{}
foreach ($file in (Get-ChildItem "$dir\Project","$dir\Scripted","$dir\Overlay" -Force -File -Recurse)) {
    $files[$file.FullName.Substring($dir.Length + 1).Replace('\','/')] = (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()
}
$profileName = if ($Upright) { 'v5-mono-upright' } elseif ($Optics) { 'v5-mono-optics' } elseif ($EyeScale -eq '0.75') { 'v5-mono-scale75' } elseif ($EyeScale -eq '1.25') {
    'v5-mono-scale125'
} elseif ($Resize) { 'v5-mono-resize' } elseif ($TargetLoss) { 'v5-mono-target-loss' } elseif ($SessionReset) {
    'v5-mono-session-reset'
} elseif ($MSAA4xRecovery) { 'v5-mono-msaa4x-recovery' } elseif ($MSAA4x) { 'v5-mono-msaa4x' } else { 'v5-mono' }
@{ profile=$profileName; files=$files; editor=(Get-Item -LiteralPath $Editor).FullName; editorHash=(Get-FileHash $Editor).Hash.ToLowerInvariant() } |
    ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 "$dir\preflight.json"
"Prepared $dir. Offline only. Preflight SHA256 $((Get-FileHash "$dir\preflight.json").Hash)"
