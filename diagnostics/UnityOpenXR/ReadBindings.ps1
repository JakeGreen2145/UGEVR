# Rows are ordered by profile, hand and action (stick, trigger, squeeze, primary, aim, grip).
param([Parameter(Mandatory)][string]$Log)
$ErrorActionPreference = 'Stop'
$lines = @(Get-Content -LiteralPath $Log | Where-Object { $_ -match 'OPENXR_BINDING' })
$expected = @(
    'OPENXR_BINDING game=steam:1001 touch=5 index=10'
    $row = 0
    foreach ($hand in 'TouchLeft','TouchRight','IndexLeft','IndexRight') {
        $side = if ($hand.EndsWith('Left')) { 'left' } else { 'right' }
        $components = switch ($hand) {
            TouchLeft  { 'thumbstick','squeeze/value','trigger/value','y/click','aim/pose','grip/pose' }
            IndexRight { 'thumbstick','squeeze/value','trigger/value','b/click','aim/pose','grip/pose' }
            default    { 'thumbstick','trigger/value','squeeze/value','a/click','aim/pose','grip/pose' }
        }
        foreach ($part in $components) {
            "OPENXR_BINDING row=$row path=/user/hand/$side/input/$part"
            ++$row
        }
    }
)
if ($lines.Count -ne 25) { throw 'Missing or extra binding markers' }
$suffix = if ($lines[0].EndsWith(' ', [StringComparison]::Ordinal)) { ' ' } else { '' }
for ($i = 0; $i -lt 25; ++$i) {
    if (!$lines[$i].Equals($expected[$i] + $suffix, [StringComparison]::Ordinal)) {
        throw "Unexpected binding marker $i"
    }
}
[ordered]@{game='steam:1001'; touch=5; index=10; paths=24}
