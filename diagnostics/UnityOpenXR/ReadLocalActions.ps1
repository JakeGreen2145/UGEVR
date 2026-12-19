param([Parameter(Mandatory)][string]$Log)
$ErrorActionPreference = 'Stop'
$actual = @(Get-Content -LiteralPath $Log | Where-Object { $_ -match 'LOCAL_ACTION|OPENXR_ACTION' })
$expected = @(
    'LOCAL_ACTION bound=selected crossObject=refused competitor=refused'
    foreach ($i in 1..8) {
        switch ($i) {
            3 { 'LOCAL_ACTION event=Admitted frame=4 time=33333333 move=0.00 look=0.00 trigger=0.00 west=0 east=0' }
            4 { 'LOCAL_ACTION event=Sample frame=5 time=44444444 move=0.50 look=-0.25 trigger=0.75 west=1 east=1' }
            5 { 'LOCAL_ACTION event=Cancelled frame=5 time=44444444 move=0.00 look=0.00 trigger=0.00 west=0 east=0' }
        }
        $generation = if ($i -le 4) { 1 } else { 2 }
        $events = @(0,0,1,2,3,3,3,3)[$i-1]
        $before = [int]($i -eq 5)
        $after = [int]($i -eq 4)
        "LOCAL_ACTION pair=$i generation=$generation frame=$($i+1) time=$($i*11111111) eyes=2 before=$before after=$after events=$events peer=0"
    }
    'LOCAL_ACTION drained events=3 peer=0 releases=0'
    'OPENXR_ACTION native syncs=9 poses=36 spaces=4'
)
if ($actual.Count -ne $expected.Count) { throw 'Incomplete or extra local action trace' }
$suffix = if ($actual[0].EndsWith(' ',[StringComparison]::Ordinal)) { ' ' } else { '' }
for ($i = 0; $i -lt $expected.Count; ++$i) {
    if (![string]::Equals($actual[$i],$expected[$i]+$suffix,[StringComparison]::Ordinal)) {
        throw "Unexpected local action marker $i"
    }
}
[ordered]@{ pairs=8; eyeCallbacks=16; admissions=1; samples=1; cancellations=1; peerEvents=0; ordinaryReleases=0; syncs=9; poses=36; spaces=4 }
