#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FirstBuild,
    [Parameter(Mandatory)][string]$SecondBuild
)
$ErrorActionPreference = 'Stop'
$export = Join-Path $PSScriptRoot '..\..\scripts\Contributor-Artifacts.ps1'
$root = Join-Path $env:TEMP ("ugevr-artifacts-" + [guid]::NewGuid().ToString('N').Substring(0,12))
Write-Host "Private test directory: $root"
$first = & $export -BuildDirectory $FirstBuild -Destination "$root\first"
$null = & $export -BuildDirectory $SecondBuild -Destination "$root\second"

function Assert-Refusal([scriptblock]$Action, [string]$Message) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -like "$Message*") { return }
        throw
    }
    throw "Expected refusal: $Message"
}

Copy-Item -LiteralPath "$root\first\public" -Destination "$root\consumer" -Recurse
Copy-Item -LiteralPath "$root\first\private-symbols" -Destination "$root\debugger" -Recurse
$public = "$root\consumer"
$symbols = "$root\debugger"
& $export -PublicDirectory $public -ExpectedManifestHash $first.PublicManifestSha256
& $export -SymbolsDirectory $symbols -ExpectedManifestHash $first.PrivateManifestSha256
& $export -PublicDirectory $public -MatchingSymbolsDirectory $symbols
& dotnet "$public\UGEVR.Controller.dll" --help
if ($LASTEXITCODE) { throw 'Detached controller help failed.' }

$manifest = Get-Content -LiteralPath "$public\manifest.json" -Raw | ConvertFrom-Json
if ($manifest.luaOfflineExample) {
    if (!(Select-String -LiteralPath "$public\Lua-5.4.8-notices.html" -Pattern 'Permission is hereby granted' -Quiet) -or
        !(Test-Path -LiteralPath "$symbols\lua-pose.pdb" -PathType Leaf)) {
        throw 'Lua notices or private symbols are missing.'
    }
    foreach ($mode in '--off','--startup','--manual') {
        $arguments = @($mode)
        if ($mode -ne '--off') { $arguments += 'demo', "$public\height.lua" }
        $lines = @(& "$public\lua-pose.exe" @arguments)
        if ($LASTEXITCODE) { throw "Detached Lua example $mode failed." }
        if ($mode -eq '--off') {
            if ($lines.Count -ne 1 -or $lines[0] -ne 'disabled') { throw 'Unexpected detached Lua example activation.' }
        } elseif ($lines.Count -ne 2 -or $lines[0] -notmatch ' value=0$' -or $lines[1] -notmatch ' value=0\.25$') {
            throw "Detached Lua example $mode returned the wrong heights."
        }
    }
    Copy-Item -LiteralPath "$symbols\lua-pose.pdb" -Destination $public
    Assert-Refusal { & $export -PublicDirectory $public } 'Unexpected artifact inventory'
    Remove-Item -LiteralPath "$public\lua-pose.pdb"
    [IO.File]::AppendAllText("$public\height.lua", 'modified')
    Assert-Refusal { & $export -PublicDirectory $public } 'Checksum mismatch'
    Copy-Item -LiteralPath "$root\first\public\height.lua" -Destination $public -Force
}

Assert-Refusal { & $export -PublicDirectory $public -MatchingSymbolsDirectory "$root\second\private-symbols" } 'Manifest checksum mismatch'
Assert-Refusal { & $export -BuildDirectory $FirstBuild -Destination "$root\first" } 'Destination exists'
Add-Content -LiteralPath "$public\manifest.json" -Value ' '
Assert-Refusal { & $export -PublicDirectory $public -ExpectedManifestHash $first.PublicManifestSha256 } 'Manifest checksum mismatch'
Copy-Item -LiteralPath "$root\first\public\manifest.json" -Destination $public -Force
[IO.File]::AppendAllText("$public\PoseRegistration.dll", 'modified')
Assert-Refusal { & $export -PublicDirectory $public } 'Checksum mismatch'
[IO.File]::AppendAllText("$symbols\UnityVRRenderBridge.pdb", 'modified')
Assert-Refusal { & $export -SymbolsDirectory $symbols } 'Checksum mismatch'

New-Item -ItemType Directory -Path "$root\bad-build" | Out-Null
Copy-Item -LiteralPath (Join-Path $FirstBuild 'out') -Destination "$root\bad-build" -Recurse
Copy-Item -LiteralPath (Join-Path $FirstBuild 'provenance.json') -Destination "$root\bad-build"
[IO.File]::AppendAllText("$root\bad-build\out\UnityVRRenderBridge.pdb", 'modified')
Assert-Refusal { & $export -BuildDirectory "$root\bad-build" -Destination "$root\refused" } 'Checksum mismatch'
if (Test-Path -LiteralPath "$root\refused") { throw 'Rejected input left an export.' }
Write-Host 'Contributor artifact checks passed.'
