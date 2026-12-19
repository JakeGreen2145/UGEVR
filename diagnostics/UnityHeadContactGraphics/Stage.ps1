param(
    [Parameter(Mandatory)]
    [string] $Destination
)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Destination) { throw "Expected new staging directory: $Destination" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$compileProject = Join-Path $root 'tests/HeadContactGraphics/HeadContactGraphics.csproj'
[xml] $compile = Get-Content -LiteralPath $compileProject
$sourcePaths = $compile.Project.ItemGroup.Compile.Include -split ';'
$assets = Join-Path $Destination 'Project/Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null
$sourceFiles = @($sourcePaths | ForEach-Object {
    Get-Item -Path (Join-Path (Split-Path $compileProject) $_)
})
$sourceFiles += Get-Item -LiteralPath (Join-Path $root 'sdk/roomscale/HeadContactWorldFade.shader')
$sourceFiles | ForEach-Object {
    $folder = if ($_.Name -eq 'BuildHeadContactGraphics.cs') { $editor } else { $assets }
    $target = Join-Path $folder $_.Name
    if (Test-Path -LiteralPath $target) { throw "Duplicate source name: $target" }
    Copy-Item -LiteralPath $_.FullName -Destination $target
    $sourceHash = (Get-FileHash -LiteralPath $_.FullName).Hash
    if ($sourceHash -ne (Get-FileHash -LiteralPath $target).Hash) { throw "Source changed while staging: $target" }
    [pscustomobject]@{ Source = $_.FullName; Staged = $target; SHA256 = $sourceHash }
} | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $Destination 'source-hashes.json')
git -C $root rev-parse HEAD | Set-Content -LiteralPath (Join-Path $Destination 'source-commit.txt')
if ($LASTEXITCODE -ne 0) { throw 'Cannot record exact source commit.' }
