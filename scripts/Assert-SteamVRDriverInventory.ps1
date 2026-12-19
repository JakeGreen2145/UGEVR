# Read one complete private vrserver log snapshot. Never connect to the runtime.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Log,
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$ServerPid,
    [Parameter(Mandatory)][string]$Config,
    [Parameter(Mandatory)][string]$Runtime,
    [Parameter(Mandatory)][string]$Driver,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedSha256,
    [switch]$RequireExit
)
$ErrorActionPreference = 'Stop'
if ($RequireExit -and !$ExpectedSha256) { throw 'Completed inventory requires the retained log SHA256.' }
$base = Split-Path $Config -Parent
if ((Split-Path $base -Leaf) -cnotmatch '^openvr-[a-f0-9]{32}$' -or
    $Config -ne (Join-Path $base 'config') -or $Log -ne (Join-Path $base 'logs\vrserver.txt') -or
    $Driver -notlike '*\driver\bin\win64\driver_unityvrtest.dll') {
    throw 'Expected private config, sibling server log and diagnostic driver paths.'
}
foreach ($path in $base,(Split-Path $Log -Parent),$Log,$Config) {
    $item = Get-Item -LiteralPath $path
    if ($item.FullName -ne $path -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected simulator path $path"
    }
}

# Hash and parse the same bytes. A writer may be active during preflight.
$stream = [IO.File]::Open($Log, 'Open', 'Read', 'ReadWrite')
try {
    $length = $stream.Length
    if ($length -le 0 -or $length -gt 64MB) { throw 'Missing or oversized server log.' }
    $buffer = [byte[]]::new($length)
    $offset = 0
    while ($offset -lt $length) {
        $read = $stream.Read($buffer, $offset, $length - $offset)
        if (!$read) { throw 'Server log truncated during read.' }
        $offset += $read
    }
    if ($stream.Length -ne $length) { throw 'Server log changed during read.' }
} finally { $stream.Dispose() }
$sha = [Security.Cryptography.SHA256]::Create()
try { $digest = [BitConverter]::ToString($sha.ComputeHash($buffer)).Replace('-','') }
finally { $sha.Dispose() }
if ($ExpectedSha256 -and $digest -ne $ExpectedSha256) { throw 'Server log SHA256 mismatch.' }
$content = [Text.UTF8Encoding]::new($false,$true).GetString($buffer)
if ($buffer[-1] -ne 10 -or $content.Contains([char]0) -or $content -match '\r(?!\n)') {
    throw 'Incomplete or malformed server log.'
}
$serial = 'unityvr-diagnostic-simulated-hmd-001'
$serverVersion = '2.19.7'
$startup = "vrserver $serverVersion startup with PID=$ServerPid, config=$Config, runtime=$Runtime, arch=win64"
$provider = "Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from $Driver"
$lines = $content -split '\r?\n'
$recordPrefix = '^[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d{2}:\d{2}:\d{2}\.\d{3} \[Info\] - '
$inventory = @($lines -match 'Loaded\s+server\s+driver')
if ($inventory.Count -ne 1) {
    throw "Expected one server driver. Observed $($inventory.Count). $($inventory -join ' | ')"
}
$started = $activated = $loaded = $active = $exited = $false
foreach ($line in $lines) {
    if (!$line) { continue }
    if ($exited) { throw 'Unexpected log records after graceful exit.' }
    if ($line -match 'startup\s+with\s+PID|started\s+activation|server[\s_-]*driver|IServerTrackedDeviceProvider|Active\s+HMD\s+set|Graceful exit' -and
        $line -cnotmatch $recordPrefix) { throw "Malformed server evidence. $line" }
    if ($line -match 'startup\s+with\s+PID') {
        if ($started -or $line -notmatch ($recordPrefix + [regex]::Escape($startup) + '$')) {
            throw "Wrong or repeated server startup. $line"
        }
        $started = $true
    }
    if ($line -match 'started\s+activation\s+of\s+tracked\s+device') {
        if (!$started -or $line -cnotmatch " \[Info\] - Driver 'unityvrtest' started activation of tracked device with serial number 'unityvr-diagnostic-(simulated-hmd-001|left|right)'$") {
            throw "Unexpected tracked device activation. $line"
        }
        if ($Matches[1] -eq 'simulated-hmd-001') {
            if ($activated) { throw 'Repeated simulator activation.' }
            $activated = $true
        }
    }
    if ($line -cmatch ' \[Info\] - +driver unityvrtest implements interfaces (?:I\w+_\d+ *)+$') { continue }
    if ($line -match '\bserver[\s_-]*driver|IServerTrackedDeviceProvider|implements interfaces .*TrackedDeviceServerDriver') {
        if (!$activated -or $loaded -or $line -notmatch ($recordPrefix + [regex]::Escape($provider) + '$')) {
            throw "Unexpected server driver inventory. $line"
        }
        $loaded = $true
    }
    if ($line -match 'Active\s+HMD\s+set') {
        if (!$loaded -or $active -or !$line.EndsWith(" [Info] - Active HMD set to unityvrtest.$serial", [StringComparison]::Ordinal)) {
            throw "Unexpected active headset. $line"
        }
        $active = $true
    }
    if ($line -match 'Graceful exit') {
        if (!$active -or !$RequireExit -or !$line.EndsWith(' [Info] - [vrserver] Graceful exit')) {
            throw 'Unexpected server exit.'
        }
        $exited = $true
    }
}
if (!$active -or ($RequireExit -and !$exited)) { throw 'Incomplete simulator inventory.' }
[pscustomobject]@{
    serverVersion=$serverVersion; serverPid=$ServerPid; config=$Config; runtime=$Runtime; log=$Log; logSha256=$digest
    logBytes=$length; loadedDrivers=@('unityvrtest'); driverPath=$Driver; serial=$serial; gracefulExit=$exited
    openXRBindingVerified=$false
}
