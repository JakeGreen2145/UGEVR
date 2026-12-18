#requires -Version 7.0
# Public operations only. No game, runtime, existing installation or real distribution required.
$ErrorActionPreference = 'Stop'
$manager = Join-Path $PSScriptRoot 'Manage-Installation.ps1'
if (-not (Test-Path -LiteralPath $manager -PathType Leaf)) { throw 'Missing installation manager.' }
$parent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.local-tools/installation-tests'))
$testRoot = Join-Path $parent ([guid]::NewGuid().ToString('N'))
$plugin = 'BepInEx/plugins/UGEVR.dll'
$bridge = 'BepInEx/plugins/bridge.dll'
$loader = @('winhttp.dll','doorstop_config.ini','BepInEx/core/BepInEx.dll')
$passed = 0

function WriteFixture([string]$Root, [string]$Relative, [string]$Value) {
    $path = Join-Path $Root $Relative
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $Value)
}
function AssertContent([string]$Root, [string]$Relative, [string]$Expected) {
    $path = Join-Path $Root $Relative
    if ([IO.File]::ReadAllText($path) -cne $Expected) { throw "Changed fixture content at $path" }
}
function AssertMissing([string]$Root, [string]$Relative) {
    if (Test-Path -LiteralPath (Join-Path $Root $Relative)) { throw "Unexpected $Relative under $Root" }
}
function AssertRefused([scriptblock]$Action, [string]$Reason) {
    try { $null = & $Action } catch { return }
    throw "Expected refusal for $Reason"
}
function AssertState($Result, [string]$State, [int]$Count) {
    if (@($Result).Count -ne 1 -or $Result.state -cne $State -or
        $null -eq $Result.generation_count -or $Result.generation_count -ne $Count) {
        throw "Expected $State with $Count generations. Received $($Result | ConvertTo-Json -Compress)"
    }
}
function NewFixture([string]$Name) {
    $root = Join-Path $testRoot $Name
    $game = Join-Path $root 'game'
    WriteFixture $game 'Game.exe' 'synthetic game'
    WriteFixture $game 'prefs.txt' 'original preferences'
    foreach ($file in $loader) { WriteFixture $game $file "matching $file" }
    return @{ GameExecutable=(Join-Path $game 'Game.exe'); InstallDirectory=(Join-Path $root 'installation') }
}
function NewPayload([hashtable]$Fixture, [int]$Version, [switch]$OmitBridge) {
    $distribution = Join-Path (Split-Path $Fixture.InstallDirectory -Parent) "payload-$Version"
    foreach ($file in $loader) { WriteFixture $distribution $file "matching $file" }
    WriteFixture $distribution $plugin "plugin $Version"
    if (-not $OmitBridge) { WriteFixture $distribution $bridge "bridge $Version" }
    return $distribution
}

$null = [IO.Directory]::CreateDirectory($testRoot)
try {
    $fixture = NewFixture 'upgrade and remove'
    $game = Split-Path $fixture.GameExecutable -Parent
    $v1 = NewPayload $fixture 1
    WriteFixture $game $plugin 'original mod'
    AssertState (& $manager -Operation Status @fixture) 'absent' 0
    AssertRefused { & $manager -Operation Install @fixture -DistributionRoot $v1 } 'unapproved replacement'
    AssertContent $game $plugin 'original mod'
    AssertMissing $game $bridge
    AssertState (& $manager -Operation Install @fixture -DistributionRoot $v1 -ReplaceRelativePath $plugin) 'active' 1
    AssertContent $game $plugin 'plugin 1'
    AssertContent $game $bridge 'bridge 1'
    WriteFixture $game 'prefs.txt' 'user preferences'
    foreach ($version in 2,3) {
        $payload = NewPayload $fixture $version
        AssertState (& $manager -Operation Update @fixture -DistributionRoot $payload) 'active' $version
        AssertState (& $manager -Operation Status @fixture) 'active' $version
        AssertContent $game $plugin "plugin $version"
        AssertContent $game $bridge "bridge $version"
    }
    AssertState (& $manager -Operation Rollback @fixture) 'active' 2
    AssertState (& $manager -Operation Recover @fixture) 'active' 2
    AssertContent $game $plugin 'plugin 2'
    AssertContent $game $bridge 'bridge 2'
    AssertState (& $manager -Operation Remove @fixture) 'removed' 0
    AssertState (& $manager -Operation Recover @fixture) 'removed' 0
    AssertContent $game $plugin 'original mod'
    AssertMissing $game $bridge
    AssertContent $game 'prefs.txt' 'user preferences'
    foreach ($file in $loader) { AssertContent $game $file "matching $file" }
    $passed++

    $fixture = NewFixture 'reused loader conflict'
    $game = Split-Path $fixture.GameExecutable -Parent
    $v1 = NewPayload $fixture 1
    $v2 = NewPayload $fixture 2
    WriteFixture $v2 'winhttp.dll' 'new loader'
    AssertState (& $manager -Operation Install @fixture -DistributionRoot $v1) 'active' 1
    AssertRefused { & $manager -Operation Update @fixture -DistributionRoot $v2 } 'replacement of a reused loader'
    AssertContent $game 'winhttp.dll' 'matching winhttp.dll'
    AssertContent $game $plugin 'plugin 1'
    AssertState (& $manager -Operation Update @fixture -DistributionRoot $v2 -ReplaceRelativePath 'winhttp.dll') 'active' 2
    AssertContent $game 'winhttp.dll' 'new loader'
    AssertState (& $manager -Operation Remove @fixture) 'removed' 0
    foreach ($file in $loader) { AssertContent $game $file "matching $file" }
    $passed++

    $fixture = NewFixture 'incomplete payload'
    $game = Split-Path $fixture.GameExecutable -Parent
    $v1 = NewPayload $fixture 1
    $v2 = NewPayload $fixture 2 -OmitBridge
    AssertState (& $manager -Operation Install @fixture -DistributionRoot $v1) 'active' 1
    AssertRefused { & $manager -Operation Update @fixture -DistributionRoot $v2 } 'missing previously installed file'
    AssertState (& $manager -Operation Status @fixture) 'active' 1
    AssertContent $game $plugin 'plugin 1'
    AssertContent $game $bridge 'bridge 1'
    AssertState (& $manager -Operation Remove @fixture) 'removed' 0
    AssertMissing $game $plugin
    AssertMissing $game $bridge
    $passed++

    $fixture = NewFixture 'identity'
    $game = Split-Path $fixture.GameExecutable -Parent
    $v1 = NewPayload $fixture 1
    AssertState (& $manager -Operation Install @fixture -DistributionRoot $v1) 'active' 1
    WriteFixture $game 'Other.exe' 'synthetic game'
    $other = NewFixture 'different root'
    foreach ($wrong in (Join-Path $game 'Other.exe'), $other.GameExecutable) {
        AssertRefused {
            & $manager -Operation Remove -GameExecutable $wrong -InstallDirectory $fixture.InstallDirectory
        } 'different executable path or root'
        AssertContent $game $plugin 'plugin 1'
    }
    WriteFixture $game 'Game.exe' 'new executable bytes'
    AssertRefused { & $manager -Operation Remove @fixture } 'changed executable hash'
    AssertContent $game 'Game.exe' 'new executable bytes'
    AssertContent $game $plugin 'plugin 1'
    WriteFixture $game 'Game.exe' 'synthetic game'
    AssertState (& $manager -Operation Remove @fixture) 'removed' 0
    $passed++

    foreach ($operation in 'Update','Rollback','Remove') {
        $fixture = NewFixture "external edit before $operation"
        $game = Split-Path $fixture.GameExecutable -Parent
        $v1 = NewPayload $fixture 1
        $v2 = NewPayload $fixture 2
        AssertState (& $manager -Operation Install @fixture -DistributionRoot $v1) 'active' 1
        AssertState (& $manager -Operation Update @fixture -DistributionRoot $v2) 'active' 2
        $extra = @{}
        if ($operation -eq 'Update') { $extra.DistributionRoot = NewPayload $fixture 3 }
        WriteFixture $game $plugin 'external mod edit'
        $status = & $manager -Operation Status @fixture
        AssertState $status 'active' 2
        if ($status.changed_files.Count -ne 1 -or $status.changed_files[0].Replace('\','/') -ne $plugin) {
            throw 'Status did not identify the externally edited plugin.'
        }
        AssertRefused { & $manager -Operation $operation @fixture @extra } "external edit before $operation"
        AssertContent $game $plugin 'external mod edit'
        AssertContent $game $bridge 'bridge 2'
        AssertContent $game 'prefs.txt' 'original preferences'
        $passed++
    }
    $fixture = NewFixture 'original backup verification'
    $game = Split-Path $fixture.GameExecutable -Parent
    WriteFixture $game $plugin 'original mod'
    $first = & $manager -Operation Install @fixture -DistributionRoot (NewPayload $fixture 1) -ReplaceRelativePath $plugin
    $null = & $manager -Operation Update @fixture -DistributionRoot (NewPayload $fixture 2)
    $backup = Join-Path $fixture.InstallDirectory "generations/$($first.generations[0])/backups"
    WriteFixture $backup $plugin 'damaged backup'
    AssertRefused { & $manager -Operation Remove @fixture } 'corrupted original backup before removing newer generation'
    AssertContent $game $plugin 'plugin 2'
    AssertContent $game $bridge 'bridge 2'
    AssertState (& $manager -Operation Status @fixture) 'active' 2
    WriteFixture $backup $plugin 'original mod'
    $lease = [IO.File]::Open((Join-Path $fixture.InstallDirectory 'installation.lock'), 'Open', 'ReadWrite', 'None')
    try {
        AssertRefused { & $manager -Operation Rollback @fixture } 'installation lease already held'
        AssertContent $game $plugin 'plugin 2'
    } finally { $lease.Dispose() }
    AssertState (& $manager -Operation Remove @fixture) 'removed' 0
    AssertContent $game $plugin 'original mod'
    $passed++

    $fixture = NewFixture 'executable and root protection'
    $game = Split-Path $fixture.GameExecutable -Parent
    $v1 = NewPayload $fixture 1
    $unsafe = @{ GameExecutable=$fixture.GameExecutable; InstallDirectory=(Join-Path $game 'receipts') }
    AssertRefused { & $manager -Operation Install @unsafe -DistributionRoot $v1 } 'journal inside the game'
    AssertMissing $game 'receipts'
    $exe = Split-Path $fixture.GameExecutable -Leaf
    $original = [IO.File]::ReadAllText($fixture.GameExecutable)
    WriteFixture $v1 $exe 'replacement'
    AssertRefused { & $manager -Operation Install @fixture -DistributionRoot $v1 -ReplaceRelativePath $exe } 'payload replacing the executable'
    AssertContent $game $exe $original
    AssertMissing $game $plugin
    $passed++
    Write-Output "PASS: $passed persistent installation scenarios using synthetic files."
} finally {
    $resolved = (Resolve-Path -LiteralPath $testRoot).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolved) -ne $parent -or [IO.Path]::GetFileName($resolved) -notmatch '^[0-9a-f]{32}$' -or
        ((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unsafe installation test cleanup path.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
