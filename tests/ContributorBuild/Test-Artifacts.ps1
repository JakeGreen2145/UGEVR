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
