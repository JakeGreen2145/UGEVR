# Compile the sleep-only player source against engine metadata. Execute the
# plain callback state machine only. No editor, player or runtime invocation.
$ErrorActionPreference = 'Stop'
$unity = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine'
$fixture = Split-Path $PSScriptRoot -Parent
$out = Join-Path ([IO.Path]::GetTempPath()) ("sleep-eyes-" + [guid]::NewGuid().ToString('N') + ".exe")
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror "/out:$out" /main:SleepEyeChecks `
        "/reference:$unity\UnityEngine.CoreModule.dll" "/reference:$unity\UnityEngine.PhysicsModule.dll" `
        "/reference:$unity\UnityEngine.dll" "$fixture\OpenXRProbe.cs" "$fixture\EdgeOcclusionProbe.cs" `
        "$fixture\EdgeOcclusionOracle.cs" "$PSScriptRoot\OpenXRSleepEyes.cs" "$PSScriptRoot\SleepEyeChecks.cs"
    if ($LASTEXITCODE) { throw 'Sleep eye reference compile failed' }
    & $out
    if ($LASTEXITCODE) { throw 'Sleep eye contract failed' }
} finally {
    if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out }
}

. "$PSScriptRoot\ReadSleepEyes.ps1"
$prefix = 'OPENXR_PROBE_SLEEP_PAIR pair=6 generation=1 frame=12 time=5122222221'
$good = "$prefix unity=31 left=-7 right=5 eyes=12"
$last = @{unity=25}
foreach ($line in $good,"$good ") {
    $pair = Read-SleepEyes $line $prefix 6 $last
    if (!$pair -or $pair.left -ne -7 -or $pair.right -ne 5 -or $pair.unity -ne 31 -or $pair.eyes -ne 12) {
        throw 'Missing paired sleep callbacks'
    }
}
foreach ($line in @($prefix, "$good  ", "$good extra", $good.Replace('31','30'), $good.Replace('31','25'),
    $good.Replace('-7','0'), $good.Replace('-7','5'), $good.Replace('-7','-2147483649'),
    $good.Replace('right=5','right=2147483648'), $good.Replace('eyes=12','eyes=14'))) {
    if (Read-SleepEyes $line $prefix 6 $last) { throw "Accepted invalid eye row $line" }
}
Write-Output 'PASS sleep eye receipt bounds, identity and chronology'
