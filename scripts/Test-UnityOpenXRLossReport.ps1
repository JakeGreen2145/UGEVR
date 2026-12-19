$ErrorActionPreference = 'Stop'
$reader = Join-Path $PSScriptRoot 'Read-UnityOpenXRLoss.ps1'
$log = [IO.Path]::GetTempFileName()
$info = '[Info   :Unity VR injector proof of concept]'
$err = '[Error  :Unity VR injector proof of concept]'
$status = 'tick=3 failedCall=none loaderError=0 failure=-2147483648 restart=Session reason=9 outcome=Submitted finished=2'
$cleanup = "phase=Drained $status color=0 space=0 session=0 instance=0"
$trace = @(
    "$info OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre."
    'OPENXR_PROBE_LOSS_PAIR generation=1 frame=2 time=11111111 fresh=yes camera=main'
    "$info OpenXR session lost. Attempting one replacement. phase=Failed $status"
    "$info OpenXR cleanup $cleanup"
    "OPENXR_PROBE_LOSS_DRAIN owner=1 created=1 lost=1 retired=1 valid=1 time=11111111 $cleanup"
    'OPENXR_PROBE_LOSS_PAIR generation=2 frame=2 time=22222222 fresh=yes camera=main'
    "$err OpenXR stopped. System.InvalidOperationException: OpenXR restart refused. Restart the player. phase=Failed $status"
    "$info OpenXR cleanup $cleanup"
    "OPENXR_PROBE_LOSS_DRAIN owner=2 created=2 lost=2 retired=2 valid=2 time=22222222 $cleanup"
    'OPENXR_PROBE_LOSS_STOP replacements=1 terminalPasses=3 openvr=absent'
    "OPENXR_PROBE_CLEANUP $cleanup"
    'OPENXR_PROBE_OK pairs=2 time=22222222 passes=18'
)
function Read-LossFixture([string[]]$lines, [int]$exitCode=0) {
    [IO.File]::WriteAllLines($log, $lines)
    & $reader -Log $log -ExitCode $exitCode
}
try {
    $report = Read-LossFixture $trace
    if (!$report.passed -or !$report.terminal -or $report.pairs -ne 2 -or
        $report.drains -ne 2 -or $report.replacements -ne 1) { throw "Valid loss trace refused. $($report.failure)" }
    foreach ($i in 0..($trace.Length-1)) {
        $missing = $trace[@(0..($trace.Length-1) | Where-Object { $_ -ne $i })]
        if ((Read-LossFixture $missing).passed) { throw "Accepted missing event $i" }
    }
    foreach ($edit in @(
        @(3,'color=0','color=-1'), @(7,'space=0','space=-1'), @(8,'instance=0','instance=3'),
        @(4,'session=0','session=-3'), @(5,'generation=2','generation=1'), @(5,'22222222','11111111'),
        @(5,'fresh=yes','fresh=no'), @(8,'valid=2','valid=1'), @(6,'reason=9','reason=14'),
        @(9,'absent','present'), @(11,'passes=18','passes=361')
    )) {
        $changed = $trace.Clone()
        $changed[$edit[0]] = $changed[$edit[0]].Replace($edit[1],$edit[2])
        if ((Read-LossFixture $changed).passed) { throw "Accepted invalid $edit" }
    }
    if ((Read-LossFixture ($trace + $trace[2])).passed -or (Read-LossFixture $trace 1).passed -or
        (Read-LossFixture ($trace + "$info BOOT Unity=2019")).passed) { throw 'Accepted extra restart, bad exit or fallback' }
    'Loss report passed generation, pixel, replacement, independent cleanup, terminal and fallback controls.'
} finally { Remove-Item -LiteralPath $log }
