# Independent oracle for the two four-frame phases. The ninth prediction is abandoned on drain.
param([Parameter(Mandatory)][string]$Log, [switch]$BindingClient)
$ErrorActionPreference = 'Stop'
if ([bool](Select-String -LiteralPath $Log -Pattern 'OPENXR_BINDING' -Quiet) -ne [bool]$BindingClient) {
    throw 'Wrong recording binding mode'
}
$actual = @(Get-Content -LiteralPath $Log | Where-Object { $_ -match 'OPENXR_ACTION' })
$expected = @(
    foreach ($id in 1,2) {
        foreach ($step in 1..4) {
            $sample = ($id-1)*4 + $step
            $recipient = if ($step -lt 3) { 0 } else { $id }
            if ($step -eq 3) { "add recipient=$id generation=$id" }
            if ($step -eq 4) { "write recipient=$id move=0.50,0.00 look=0.00,-0.25 buttons=1010 trigger=0.75" }
            "pair generation=$id frame=$($sample+1) time=$($sample*11111111) profile=$id epoch=$($id-1) poses=1,2,3,4 sample=$sample recipient=$recipient"
        }
        "cancel recipient=$id move=0.00,0.00 look=0.00,0.00 buttons=0000 trigger=0.00"
        "removed recipient=$id"
    }
    'closed recipients=2'
    'native syncs=9 poses=36 spaces=4'
)
if ($actual.Count -ne $expected.Count) { throw "Incomplete or extra action trace ($($actual.Count))" }
# Unity appends one ASCII space to every marker. The direct host emits none.
$suffix = if ($actual[0].EndsWith(' ', [StringComparison]::Ordinal)) { ' ' } else { '' }
for ($i = 0; $i -lt $expected.Count; $i++) {
    if (!$actual[$i].Equals("OPENXR_ACTION $($expected[$i])$suffix", [StringComparison]::Ordinal)) {
        throw "Unexpected action event $i ($($actual[$i]))"
    }
}
[ordered]@{recipient='recording'; pairs=8; syncs=9; profiles=@('Touch','Index'); admissions=2; cancellations=2; removals=2}
