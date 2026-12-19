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
$luaPublicFiles = @('lua-pose.exe','height.lua','Lua-5.4.8-notices.html')
$luaSymbolFiles = @('lua-pose.pdb')

$frontendPublicFiles = @('UGEVR.Frontend.dll','UGEVR.Frontend.deps.json','UGEVR.Frontend.runtimeconfig.json')
$frontendSymbolFiles = @('UGEVR.Frontend.pdb')

function Test-FrontendVariant($Record) {
    if (!$Record.PSObject.Properties['consoleFrontend']) { return $false }
    if ($Record.consoleFrontend -isnot [bool] -or !$Record.consoleFrontend) {
        throw 'Invalid console frontend provenance.'
    }
    return $true
}

function Test-LuaVariant($Record) {
    if (!$Record.PSObject.Properties['luaOfflineExample']) { return $false }
    $lua = $Record.luaOfflineExample
    if (!$lua -or (Compare-Object @('version','sourceArchiveSha256','tarVersion','tarSha256') @($lua.PSObject.Properties.Name)) -or
        $lua.version -cne '5.4.8' -or
        $lua.sourceArchiveSha256 -ne '4F18DDAE154E793E46EEAB727C59EF1C0C0C2B744E7B94219710D76F530629AE' -or
        $lua.tarVersion -isnot [string] -or [string]::IsNullOrWhiteSpace($lua.tarVersion) -or
        $lua.tarSha256 -isnot [string] -or $lua.tarSha256 -notmatch '^[a-fA-F0-9]{64}$') {
        throw 'Invalid offline Lua example provenance.'
    }
    return $true
}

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
    $record = Read-Manifest $Directory $ExpectedHash
    if ($record.kind -ne 'private-symbols') { throw 'Expected a private symbol manifest.' }
    $path = Join-Path $Directory 'provenance.json'
    if ((Get-PlainFileHash $path) -ne $record.sha256.'provenance.json') { throw 'Checksum mismatch: provenance.json' }
    $original = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if (Test-LuaVariant $original) { $symbolFiles = $symbolFiles + $luaSymbolFiles }
    if (Test-FrontendVariant $original) { $symbolFiles = $symbolFiles + $frontendSymbolFiles }
    $names = $symbolFiles + 'provenance.json'
    Assert-Inventory $Directory ($names + 'manifest.json')
    Assert-Hashes $Directory $names $record.sha256
    if ($original.revision -ne $record.revision) { throw 'Symbol provenance revision mismatch.' }
    foreach ($name in $symbolFiles) {
        if ($original.outputSha256.$name -ne $record.sha256.$name) { throw "Symbol provenance mismatch: $name" }
    }
    $original
}
function Test-Public($Directory, $ExpectedHash) {
    $record = Read-Manifest $Directory $ExpectedHash
    if ($record.kind -ne 'contributor-build' -or $record.symbolManifestSha256 -notmatch '^[a-fA-F0-9]{64}$') {
        throw 'Expected a contributor build manifest.'
    }
    if (Test-LuaVariant $record) { $publicFiles = $publicFiles + $luaPublicFiles }
    if (Test-FrontendVariant $record) { $publicFiles = $publicFiles + $frontendPublicFiles }
    Assert-Inventory $Directory ($publicFiles + 'manifest.json')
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
        if (($original.luaOfflineExample | ConvertTo-Json -Compress) -cne ($record.luaOfflineExample | ConvertTo-Json -Compress)) {
            throw 'Build and symbol Lua provenance differ.'
        }
        if ((Test-FrontendVariant $original) -ne (Test-FrontendVariant $record)) {
            throw "Build and symbol frontend provenance differ."
        }
        foreach ($name in $record.sha256.PSObject.Properties.Name) {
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
$exportPublicFiles = $publicFiles
$exportSymbolFiles = $symbolFiles
if (Test-LuaVariant $original) {
    $exportPublicFiles += $luaPublicFiles
    $exportSymbolFiles += $luaSymbolFiles
}
if (Test-FrontendVariant $original) {
    $exportPublicFiles += $frontendPublicFiles
    $exportSymbolFiles += $frontendSymbolFiles
}
$buildFiles = $exportPublicFiles + $exportSymbolFiles + $buildOnlyFiles
Assert-Inventory $source $buildFiles
Assert-Hashes $source $buildFiles $original.outputSha256
foreach ($name in $exportPublicFiles) {
    $bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath (Join-Path $source $name)).FullName)
    # Check ASCII and both UTF-16 alignments for Windows absolute paths.
    $views = @([Text.Encoding]::ASCII.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes))
    if ($bytes.Length -gt 1) { $views += [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1) }
    foreach ($view in $views) {
        if ($view -match '(?i)(?:[a-z]:[\\/][a-z0-9_$-][a-z0-9_. $-]*[\\/]|(?<!\\)\\\\[a-z0-9_$-][a-z0-9_. $-]*\\[a-z0-9_$-])') {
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
foreach ($name in $exportSymbolFiles) {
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
foreach ($name in $exportPublicFiles) {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $public
    $publicHashes[$name] = $original.outputSha256.$name
}
$publicManifest = [ordered]@{
    schema = 1
    kind = 'contributor-build'
    revision = $original.revision
    symbolManifestSha256 = $symbolHash
    sha256 = $publicHashes
}
if ($original.luaOfflineExample) { $publicManifest.luaOfflineExample = $original.luaOfflineExample }
if ($original.consoleFrontend) { $publicManifest.consoleFrontend = $true }
$publicHash = Write-Manifest $public $publicManifest
$null = Test-Public $public $publicHash
$null = Test-Symbols $symbols $symbolHash
[pscustomobject]@{ PublicManifestSha256 = $publicHash; PrivateManifestSha256 = $symbolHash }
