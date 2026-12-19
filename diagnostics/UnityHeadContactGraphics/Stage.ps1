param(
    [Parameter(Mandatory)]
    [string] $Destination
)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Destination) { throw "Expected new staging directory: $Destination" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$assets = Join-Path $Destination 'Project/Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null
function Get-CompileSources($relativeProject) {
    $compileProject = Join-Path $root $relativeProject
    [xml] $compile = Get-Content -LiteralPath $compileProject
    foreach ($sourcePath in ($compile.Project.ItemGroup.Compile.Include -split ';')) {
        Get-Item -Path (Join-Path (Split-Path $compileProject) $sourcePath)
    }
}
function Copy-Source($source, $folder) {
    $target = Join-Path $folder $source.Name
    if (Test-Path -LiteralPath $target) { throw "Duplicate source name: $target" }
    Copy-Item -LiteralPath $source.FullName -Destination $target
    $sourceHash = (Get-FileHash -LiteralPath $source.FullName).Hash
    if ($sourceHash -ne (Get-FileHash -LiteralPath $target).Hash) { throw "Source changed while staging: $target" }
    [pscustomobject]@{ Source = $source.FullName; Staged = $target; SHA256 = $sourceHash }
}
$manifest = @(
    Get-CompileSources 'tests/HeadContactGraphics/HeadContactGraphics.csproj' | ForEach-Object { Copy-Source $_ $assets }
    Get-CompileSources 'tests/HeadContactGraphics/Editor/HeadContactGraphics.Editor.csproj' | ForEach-Object { Copy-Source $_ $editor }
    Copy-Source (Get-Item -LiteralPath (Join-Path $root 'sdk/roomscale/HeadContactWorldFade.shader')) $assets
)
$manifest | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $Destination 'source-hashes.json')
git -C $root rev-parse HEAD | Set-Content -LiteralPath (Join-Path $Destination 'source-commit.txt')
if ($LASTEXITCODE -ne 0) { throw 'Cannot record exact source commit.' }
