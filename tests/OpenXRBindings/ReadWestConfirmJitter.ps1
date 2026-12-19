param(
    [Parameter(Mandatory)][string]$Log,
    [Parameter(Mandatory)][ValidateSet(1,2)][int]$Profile
)
$ErrorActionPreference = 'Stop'

# Ordered receipt values from the independent scenario. Cancelled rows repeat
# the previous frame identity and must show neutral rather than a release.
$expected = @(
    '1 4 Admitted 0 0 0.000'
    '1 5 Sample 1 0 0.790'
    '1 6 Sample 1 1 0.810'
    '1 7 Sample 1 1 0.799'
    '1 8 Sample 1 1 0.601'
    '1 9 Sample 1 0 0.599'
    '1 10 Sample 0 0 0.810'
    '1 11 Sample 0 0 0.021'
    '1 12 Sample 0 0 0.800'
    '1 13 Sample 0 0 0.000'
    '1 14 Sample 1 1 0.800'
    '1 15 Sample 1 1 0.750'
    '1 15 Cancelled 0 0 0.000'
    '2 19 Admitted 0 0 0.000'
    '2 20 Sample 1 1 0.810'
    '2 21 Sample 0 0 0.599'
    '2 21 Cancelled 0 0 0.000'
)

$index = 0
$suffix = $null
$reader = [IO.File]::OpenText((Resolve-Path -LiteralPath $Log).Path)
try {
    while ($null -ne ($line = $reader.ReadLine())) {
        if (!$line.StartsWith('WEST_CONFIRM', [StringComparison]::Ordinal)) { continue }
        if ($index -ge $expected.Count) { throw 'Extra West/Confirm receipt.' }
        if ($null -eq $suffix) { $suffix = if ($line.EndsWith(' ')) { ' ' } else { '' } }
        $generation, $frame, $phase, $west, $confirm, $trigger = $expected[$index].Split(' ')
        $wanted = "WEST_CONFIRM profile=$Profile generation=$generation frame=$frame phase=$phase source=OpenXR device=0 west=$west confirm=$confirm trigger=$trigger$suffix"
        if ($line -cne $wanted) { throw "Unexpected West/Confirm receipt at index $index. Expected $wanted" }
        ++$index
    }
} finally {
    $reader.Dispose()
}
if ($index -ne $expected.Count) { throw "Incomplete West/Confirm trace: $index of $($expected.Count)." }
Write-Output "PASS West/Confirm jitter, cancellation and reconnect profile=$Profile receipts=$index"
