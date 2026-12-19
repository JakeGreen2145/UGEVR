#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EditorPath,
    [Parameter(Mandatory)][string]$BepInExArchive,
    [string]$PackageCache, [string]$CompilerRoot, [string]$SdkRoot, [string]$LuaSourceArchive
)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '..\..\scripts\Build-Contributor.ps1'
$inputs = @{} + $PSBoundParameters
$root = Join-Path $env:TEMP ("ugevr-" + [guid]::NewGuid().ToString('N').Substring(0,12))
Write-Host "Private test directory: $root"
$expected = @(
    'UnityVRInjector.dll','UnityVRInjector.pdb','UnityVRRenderBridge.dll','UnityVRRenderBridge.pdb',
    'UGEVR.Controller.exe','UGEVR.Controller.dll','UGEVR.Controller.pdb','UGEVR.Controller.deps.json',
    'UGEVR.Controller.runtimeconfig.json','UGEVR.Pose.dll','UGEVR.Pose.pdb','pose-client.obj',
    'PoseRegistration.dll','PoseRegistration.pdb'
)
$nativeSymbols = @('UnityVRRenderBridge.pdb')
if ($PSBoundParameters.ContainsKey('LuaSourceArchive')) {
    $expected += 'lua-pose.exe','lua-pose.pdb','height.lua','Lua-5.4.8-notices.html'
    $nativeSymbols += 'lua-pose.pdb'
}

function Assert-Refusal($Options, $Path, $Message) {
    try { & $build @Options -Destination $Path }
    catch {
        if ($_.Exception.Message -like "$Message*") { return }
        throw
    }
    throw "Expected refusal: $Message"
}
$bad = $inputs.Clone()
$bad.EditorPath = (Get-Command git.exe).Source
Assert-Refusal $bad "$root\wrong-editor" 'Expected Unity.exe'
$bad = $inputs.Clone()
$bad.BepInExArchive = $build
Assert-Refusal $bad "$root\wrong-loader" 'Missing or mismatched pinned input'
if ($LuaSourceArchive) {
    $bad = $inputs.Clone()
    $bad.LuaSourceArchive = "$root\missing.tar.gz"
    Assert-Refusal $bad "$root\missing-lua" 'Missing or mismatched pinned input'
    $bad.LuaSourceArchive = $build
    Assert-Refusal $bad "$root\wrong-lua" 'Missing or mismatched pinned input'
}
if (Test-Path -LiteralPath $root) { throw 'Invalid inputs left output.' }

New-Item -ItemType Directory -Path $root | Out-Null
if ($LuaSourceArchive) { & "$PSScriptRoot\Test-LuaSnapshot.ps1" -LuaSourceArchive $LuaSourceArchive -Root $root }
'<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>' |
    Set-Content "$root\Directory.Packages.props"
'<Project><Import Project="missing-sentinel.props" /></Project>' | Set-Content "$root\Directory.Build.props"
'<Project><Import Project="missing-sentinel.targets" /></Project>' | Set-Content "$root\Directory.Build.targets"
'<invalid' | Set-Content "$root\NuGet.Config"
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$tool = & "$repo\scripts\Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion '10.0.16299.0'
$compilerDirectory = (Get-Item -LiteralPath $tool.Compiler).Directory.Parent.Parent.Parent
$sdkDirectory = (Get-Item -LiteralPath (($tool.Include -split ';')[1])).Parent.Parent.Parent
$inputs.CompilerRoot = Resolve-Path -LiteralPath $compilerDirectory.FullName -Relative
$inputs.SdkRoot = Resolve-Path -LiteralPath $sdkDirectory.FullName -Relative

$oldGame = $env:UGEVR_GAME_MANAGED
$oldProperty = $env:GameManaged
try {
    $env:UGEVR_GAME_MANAGED = $env:GameManaged = "$root\absent"
    $reports = @()
    foreach ($path in "$root\a","$root\second build") {
        & $build @inputs -Destination $path
        if ($env:UGEVR_GAME_MANAGED -ne "$root\absent" -or $env:GameManaged -ne "$root\absent") {
            throw 'Caller environment changed.'
        }
        Assert-Refusal $inputs $path 'Destination exists'
        $report = Get-Content -LiteralPath "$path\provenance.json" -Raw | ConvertFrom-Json
        if ($LuaSourceArchive -and ($report.luaOfflineExample.sourceArchiveSha256 -ne (Get-FileHash -LiteralPath $LuaSourceArchive).Hash -or
                $report.luaOfflineExample.tarSha256 -ne (Get-FileHash -LiteralPath "$([Environment]::SystemDirectory)\tar.exe").Hash)) {
            throw 'Missing or inconsistent Lua input provenance.'
        }
        if ((Compare-Object $expected (Get-ChildItem -LiteralPath "$path\out" -Name -Force)) -or
            (Compare-Object $expected $report.outputSha256.PSObject.Properties.Name)) { throw 'Unexpected inventory.' }
        foreach ($name in $expected) {
            $file = Get-Item -LiteralPath "$path\out\$name"
            if (!$file.Length -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne $report.outputSha256.$name) {
                throw "Missing or inconsistent output: $name"
            }
        }
        $reports += $report
    }
} finally {
    $env:UGEVR_GAME_MANAGED = $oldGame
    $env:GameManaged = $oldProperty
}
foreach ($name in $expected) {
    if ($reports[0].outputSha256.$name -ne $reports[1].outputSha256.$name) {
        if ($name -notin $nativeSymbols) { throw "Output differs: $name" }
        Write-Warning "Native symbols differ across paths. Each report records its own $name hash."
    } else { Write-Host "Identical: $name" }
}
foreach ($report in $reports) {
    foreach ($name in $nativeSymbols) { $report.outputSha256.PSObject.Properties.Remove($name) }
}
if (($reports[0] | ConvertTo-Json -Depth 5) -cne ($reports[1] | ConvertTo-Json -Depth 5)) {
    throw 'Provenance differs beyond the native symbol hash.'
}
Write-Host 'Contributor build comparison passed (native PDBs exempt).'
