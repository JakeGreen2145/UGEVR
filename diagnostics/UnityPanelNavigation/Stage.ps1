param(
    [Parameter(Mandatory)]
    [string] $Destination
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$revision = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify source revision.' }
$dirty = git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Expected clean source checkout.' }
if (Test-Path -LiteralPath $Destination) { throw 'Expected a fresh destination.' }
$assets = Join-Path $Destination 'Project/Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null

function Copy-VerifiedAsset($sourcePath, $folder) {
    $source = Get-Item -LiteralPath $sourcePath
    $target = Join-Path $folder $source.Name
    if (Test-Path -LiteralPath $target) { throw "Duplicate source name: $target" }
    $hash = (Get-FileHash -LiteralPath $source.FullName).Hash
    Copy-Item -LiteralPath $source.FullName -Destination $target
    if ($hash -ne (Get-FileHash -LiteralPath $target).Hash) { throw "Source changed: $target" }
    [pscustomobject]@{ Source = $source.FullName; Staged = $target; SHA256 = $hash }
}

function Copy-CompileSources($relativeProject, $folder) {
    $project = Join-Path $root $relativeProject
    [xml] $compile = Get-Content -Raw -LiteralPath $project
    foreach ($relativeSource in ($compile.Project.ItemGroup.Compile.Include -split ';')) {
        Copy-VerifiedAsset (Join-Path (Split-Path $project) $relativeSource) $folder
    }
}

$manifest = @(
    Copy-CompileSources 'tests/PanelNavigation/PanelNavigation.csproj' $assets
    Copy-CompileSources 'tests/PanelNavigation/Editor/PanelNavigation.Editor.csproj' $editor
    Copy-VerifiedAsset (Join-Path $PSScriptRoot 'ScreenCameraCoverage.shader') $assets
)
$packages = Join-Path $Destination 'Project/Packages'
$settings = Join-Path $Destination 'Project/ProjectSettings'
New-Item -ItemType Directory -Path $packages, $settings | Out-Null
'{"dependencies":{"com.unity.modules.imgui":"1.0.0","com.unity.modules.ui":"1.0.0","com.unity.modules.vr":"1.0.0"}}' | Set-Content -Encoding ascii -LiteralPath (Join-Path $packages 'manifest.json')
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ascii -LiteralPath (Join-Path $settings 'ProjectVersion.txt')
$manifest | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $Destination 'source-hashes.json')
$revision | Set-Content -Encoding ascii -LiteralPath (Join-Path $Destination 'source-commit.txt')
