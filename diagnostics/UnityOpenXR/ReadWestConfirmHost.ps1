param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][ValidateSet(1,2)][int]$Profile)
$ErrorActionPreference = 'Stop'
# Bind the existing semantic oracle to the ordered callback and raw frame
# identities. The restart-only pair has no scenario sample of its own.
$lines = @(Get-Content -LiteralPath $Log | Where-Object { $_ -match 'JITTER_HOST|WEST_CONFIRM|OPENXR_ACTION|LOCAL_ACTION' })
if ($lines.Count -ne 58) { throw 'Incomplete West/Confirm host trace' }
$suffix = if ($lines[0].EndsWith(' ', [StringComparison]::Ordinal)) { ' ' } else { '' }
$expected = @(
    $count = 0
    foreach ($pair in 1..23) {
        if ($pair -in (4..16 + 20..23)) {
            $count++
            $identity = if ($pair -in 16,23) { $pair-1 } else { $pair }
            $epoch = [int]($identity -gt 15)
            "JITTER_HOST event=$count pair=$identity frame=$($identity+1) time=$($identity*11111111L) epoch=$epoch"
            'WEST_CONFIRM'
        }
        if ($pair -le 22) {
            $generation = if ($pair -le 15) { 1 } else { 2 }
            "JITTER_HOST pair=$pair generation=$generation eyes=2 events=$count"
        }
    }
    'JITTER_HOST drained pairs=22 events=17 peer=0'
    'OPENXR_ACTION native syncs=23 poses=92 spaces=4'
)
for ($i=0; $i -lt $lines.Count; ++$i) {
    if ($expected[$i] -ceq 'WEST_CONFIRM') {
        if ($lines[$i].StartsWith('WEST_CONFIRM ', [StringComparison]::Ordinal) -and
            $lines[$i].EndsWith(' ', [StringComparison]::Ordinal) -eq ($suffix -eq ' ')) { continue }
    } elseif ($lines[$i].Equals($expected[$i]+$suffix, [StringComparison]::Ordinal)) { continue }
    throw "Wrong West/Confirm host row $i"
}
& "$PSScriptRoot\..\..\tests\OpenXRBindings\ReadWestConfirmJitter.ps1" -Log $Log -Profile $Profile
