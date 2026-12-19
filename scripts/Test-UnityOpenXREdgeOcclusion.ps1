# Offline oracle and receipt checks. No Unity process or graphics device.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$name = Join-Path ([IO.Path]::GetTempPath()) ("ugevr-edge-" + [guid]::NewGuid().ToString('N'))
$reader = Join-Path $PSScriptRoot 'Read-UnityOpenXREdgeOcclusion.ps1'
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror "/out:$name.exe" `
        "$repo\diagnostics\UnityOpenXR\EdgeOcclusionOracle.cs" "$repo\tests\EdgeOcclusionContract.cs"
    if ($LASTEXITCODE) { throw 'Oracle compilation failed' }
    & "$name.exe"
    if ($LASTEXITCODE) { throw 'Oracle contract failed' }

    $lines = @(for ($i = 1; $i -le 8; ++$i) {
        "OPENXR_EDGE_PAIR $i $($i+1) $(11111111L*$i) $($i+20) $i $i $(($i-1)%4) 2"
    })
    $lines | Set-Content -LiteralPath "$name.log"
    $report = & $reader -Log "$name.log" -LastDisplayTime 88888888
    if ($report.Count -ne 8) { throw 'Missing parsed pairs' }
    $badLines = @(
        'OPENXR_EDGE_PAIR 2 3 22222222 22 2 2 1 1',
        'OPENXR_EDGE_PAIR 2 3 22222222 22 2 3 1 2',
        'OPENXR_EDGE_PAIR 2 3 22222222 23 2 2 1 2',
        'OPENXR_EDGE_PAIR 2 2 22222222 22 2 2 1 2',
        $lines[0]
    )
    foreach ($bad in $badLines) {
        @($lines[0], $bad) + $lines[2..7] | Set-Content -LiteralPath "$name.log"
        $rejected = $false
        try { $null = & $reader -Log "$name.log" -LastDisplayTime 88888888 }
        catch { $rejected = $true }
        if (!$rejected) { throw "Accepted invalid receipt: $bad" }
    }
    $static = @(for ($i = 1; $i -le 8; ++$i) {
        "OPENXR_EDGE_PAIR $i $($i+1) $(11111111L*$i) $(4*$i+20) $(4*$i+1) $(4*$i+1) 0 2"
    })
    foreach ($case in @(@{lines=$lines; time=77777777}, @{lines=$lines[0..6]; time=88888888},
            @{lines=$static; time=88888888})) {
        $case.lines | Set-Content -LiteralPath "$name.log"
        $rejected = $false
        try { $null = & $reader -Log "$name.log" -LastDisplayTime $case.time }
        catch { $rejected = $true }
        if (!$rejected) { throw 'Accepted incomplete, misassociated or static run' }
    }
    Write-Output 'Edge occlusion receipt controls passed.'
} finally {
    foreach ($ext in 'exe','log') {
        if (Test-Path -LiteralPath "$name.$ext") { Remove-Item -LiteralPath "$name.$ext" }
    }
}
