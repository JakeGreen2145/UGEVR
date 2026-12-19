#requires -Version 5.1
[CmdletBinding(DefaultParameterSetName='Verify')]
param(
    [Parameter(Mandatory, ParameterSetName='Export')][string]$BuildDirectory,
    [Parameter(Mandatory, ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory, ParameterSetName='Verify')][string]$PublicDirectory,
    [Parameter(Mandatory, ParameterSetName='VerifyPrivate')][string]$SymbolsDirectory,
    [Parameter(ParameterSetName='Verify')][string]$MatchingSymbolsDirectory,
    [Parameter(ParameterSetName='Verify')]
    [Parameter(ParameterSetName='VerifyPrivate')]
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedManifestHash
)
$ErrorActionPreference = 'Stop'
$publicFiles = @(
    'UnityVRInjector.dll','UnityVRRenderBridge.dll','UGEVR.Controller.dll',
    'UGEVR.Controller.deps.json','UGEVR.Controller.runtimeconfig.json','UGEVR.Pose.dll',
    'PoseRegistration.dll','pose-client.obj'
)
$buildOnlyFiles = @('UGEVR.Controller.exe')
$symbolFiles = @('UnityVRInjector.pdb','UnityVRRenderBridge.pdb','UGEVR.Controller.pdb',
                 'UGEVR.Pose.pdb','PoseRegistration.pdb')

function Get-PlainFileHash($Path) {
    $file = Get-Item -LiteralPath $Path -Force
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or !$file.Length) {
        throw "Expected a nonempty regular file: $Path"
    }
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}
function Assert-Inventory($Directory, $Names) {
    if (Compare-Object $Names @(Get-ChildItem -LiteralPath $Directory -Force -Name)) {
        throw "Unexpected artifact inventory: $Directory"
    }
}
function Assert-Hashes($Directory, $Names, $Hashes) {
    if (!$Hashes -or (Compare-Object $Names @($Hashes.PSObject.Properties.Name))) {
        throw "Unexpected checksum inventory: $Directory"
    }
    foreach ($name in $Names) {
        if ((Get-PlainFileHash (Join-Path $Directory $name)) -ne $Hashes.$name) {
            throw "Checksum mismatch: $name"
        }
    }
}
function Read-Manifest($Directory, $ExpectedHash) {
    $path = Join-Path $Directory 'manifest.json'
    $hash = Get-PlainFileHash $path
    if ($ExpectedHash -and $hash -ne $ExpectedHash) { throw 'Manifest checksum mismatch.' }
    $record = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($record.schema -ne 1 -or $record.revision -notmatch '^[a-fA-F0-9]{40}$') {
        throw 'Invalid artifact manifest.'
    }
    $record
}
function Test-Symbols($Directory, $ExpectedHash) {
    $names = $symbolFiles + 'provenance.json'
    Assert-Inventory $Directory ($names + 'manifest.json')
    $record = Read-Manifest $Directory $ExpectedHash
    if ($record.kind -ne 'private-symbols') { throw 'Expected a private symbol manifest.' }
    Assert-Hashes $Directory $names $record.sha256
    $original = Get-Content -LiteralPath (Join-Path $Directory 'provenance.json') -Raw | ConvertFrom-Json
    if ($original.revision -ne $record.revision) { throw 'Symbol provenance revision mismatch.' }
    foreach ($name in $symbolFiles) {
        if ($original.outputSha256.$name -ne $record.sha256.$name) { throw "Symbol provenance mismatch: $name" }
    }
    $original
}
function Test-Public($Directory, $ExpectedHash) {
    Assert-Inventory $Directory ($publicFiles + 'manifest.json')
    $record = Read-Manifest $Directory $ExpectedHash
    if ($record.kind -ne 'contributor-build' -or $record.symbolManifestSha256 -notmatch '^[a-fA-F0-9]{64}$') {
        throw 'Expected a contributor build manifest.'
    }
    Assert-Hashes $Directory $publicFiles $record.sha256
    $record
}
function Write-Manifest($Directory, $Record) {
    $path = Join-Path $Directory 'manifest.json'
    $Record | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $path -Encoding ASCII
    Get-PlainFileHash $path
}

if ($PSCmdlet.ParameterSetName -eq 'VerifyPrivate') {
    $null = Test-Symbols $SymbolsDirectory $ExpectedManifestHash
    Write-Output 'Verified private symbols.'
    return
}
if ($PSCmdlet.ParameterSetName -eq 'Verify') {
    $record = Test-Public $PublicDirectory $ExpectedManifestHash
    if ($MatchingSymbolsDirectory) {
        $original = Test-Symbols $MatchingSymbolsDirectory $record.symbolManifestSha256
        if ($original.revision -ne $record.revision) { throw 'Build and symbol revisions differ.' }
        foreach ($name in $publicFiles) {
            if ($original.outputSha256.$name -ne $record.sha256.$name) {
                throw "Build and symbol provenance differ: $name"
            }
        }
    }
    Write-Output 'Verified contributor artifacts.'
    return
}

$source = Join-Path $BuildDirectory 'out'
$provenance = Join-Path $BuildDirectory 'provenance.json'
$provenanceHash = Get-PlainFileHash $provenance
$original = Get-Content -LiteralPath $provenance -Raw | ConvertFrom-Json
if ($original.revision -notmatch '^[a-fA-F0-9]{40}$') { throw 'Invalid build revision.' }
Assert-Inventory $source ($publicFiles + $symbolFiles + $buildOnlyFiles)
Assert-Hashes $source ($publicFiles + $symbolFiles + $buildOnlyFiles) $original.outputSha256
foreach ($name in $publicFiles) {
    $bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath (Join-Path $source $name)).FullName)
    # Check ASCII and both UTF-16 alignments for Windows absolute paths.
    $views = @([Text.Encoding]::ASCII.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes))
    if ($bytes.Length -gt 1) { $views += [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1) }
    foreach ($view in $views) {
        if ($view -match '(?i)(?:[a-z]:[\\/]|\\\\)[a-z0-9_$-][a-z0-9_. $-]*[\\/]') {
            throw "Possible absolute Windows path in public artifact: $name"
        }
    }
}

$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $root) { throw 'Destination exists. Choose a fresh directory.' }
$public = Join-Path $root 'public'
$symbols = Join-Path $root 'private-symbols'
New-Item -ItemType Directory -Path $root,$public,$symbols | Out-Null
$symbolHashes = [ordered]@{ 'provenance.json' = $provenanceHash }
Copy-Item -LiteralPath $provenance -Destination $symbols
foreach ($name in $symbolFiles) {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $symbols
    $symbolHashes[$name] = $original.outputSha256.$name
}
$symbolHash = Write-Manifest $symbols ([ordered]@{
    schema = 1
    kind = 'private-symbols'
    revision = $original.revision
    sha256 = $symbolHashes
})
$publicHashes = [ordered]@{}
foreach ($name in $publicFiles) {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $public
    $publicHashes[$name] = $original.outputSha256.$name
}
$publicHash = Write-Manifest $public ([ordered]@{
    schema = 1
    kind = 'contributor-build'
    revision = $original.revision
    symbolManifestSha256 = $symbolHash
    sha256 = $publicHashes
})
$null = Test-Public $public $publicHash
$null = Test-Symbols $symbols $symbolHash
[pscustomobject]@{ PublicManifestSha256 = $publicHash; PrivateManifestSha256 = $symbolHash }
