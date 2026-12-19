#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LuaSourceArchive,
    [Parameter(Mandatory)][string]$Root
)
$ErrorActionPreference = 'Stop'

$replaceable = "$root\replaceable-lua.tar.gz"
Copy-Item -LiteralPath $LuaSourceArchive -Destination $replaceable
$snapshotHash = (Get-FileHash -LiteralPath $replaceable).Hash
$snapshotOut = New-Item -ItemType Directory -Path "$root\snapshot\out"
$tarFixture = "$root\Replace-LuaAtExtraction.ps1"
@'
$source = Join-Path $PSScriptRoot 'replaceable-lua.tar.gz'
[IO.File]::WriteAllText($source, 'Replaced at extraction')
$staged = Join-Path $PSScriptRoot 'snapshot\lua-compile\lua-5.4.8.tar.gz'
if ($args.Count -ne 2 -or $args[0] -ne '-xf' -or $args[1] -ne $staged) {
throw 'Extraction did not use the private archive snapshot.'
}
throw 'Reached verified private Lua archive.'
'@ | Set-Content -LiteralPath $tarFixture
$options = @{
    ContributorArchive = $replaceable
    ContributorOutput = $snapshotOut.FullName
    Compiler = 'unused'
    PathMapRoot = $root
    Tar = $tarFixture
}
try {
    & "$PSScriptRoot\..\..\sdk\lua\build.ps1" @options
    throw 'Expected extraction fixture to stop before compilation.'
} catch {
    if ($_.Exception.Message -ne 'Reached verified private Lua archive.') { throw }
}
if ((Get-FileHash -LiteralPath $replaceable).Hash -eq $snapshotHash -or
    (Get-FileHash -LiteralPath "$root\snapshot\lua-compile\lua-5.4.8.tar.gz").Hash -ne $snapshotHash) {
    throw 'Replacing the caller archive affected the staged extraction input.'
}
Write-Host 'Verified caller archive replacement cannot affect extraction.'

$refusedOut = New-Item -ItemType Directory -Path "$root\refused-snapshot\out"
$options.ContributorOutput = $refusedOut.FullName
try {
    & "$PSScriptRoot\..\..\sdk\lua\build.ps1" @options
    throw 'Expected staged digest mismatch before extraction.'
} catch {
    if ($_.Exception.Message -notlike 'Lua source digest mismatch.*') { throw }
}
Write-Host 'Verified mismatched staged archive is refused before extraction.'
