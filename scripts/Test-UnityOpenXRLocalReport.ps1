$ErrorActionPreference = 'Stop'
$log = [IO.Path]::GetTempFileName()
try {
    foreach ($mode in 'change','overlap') {
        $info = '[Info   :Unity VR injector proof of concept]'
        $err = '[Error  :Unity VR injector proof of concept]'
        $lines = @("$info OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.",
            'OPENXR_PROBE_LOCAL_PAIR generation=1 frame=2 time=11111111')
        if ($mode -eq 'change') {
            foreach ($period in 3..9) {
                $lines += "OPENXR_PROBE_LOCAL_PAIR generation=2 frame=$($period+1) time=$($period*11111111)"
            }
            $status = 'tick=11 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=11'
            $result = @('OPENXR_PROBE_LOCAL events=1 empty=1 pairs=8','OPENXR_PROBE_OK pairs=8 time=99999999 passes=12')
        } else {
            $status = 'tick=3 failedCall=none loaderError=0 failure=-2147483648 restart=Session reason=13 outcome=Submitted finished=2'
            $lines += "$err OpenXR stopped. System.InvalidOperationException: OpenXR restart refused. Restart the player. phase=Failed $status"
            $result = @('OPENXR_PROBE_LOCAL events=2 empty=0 pairs=1','OPENXR_PROBE_OK pairs=1 time=11111111 passes=4')
        }
        $drain = "phase=Drained $status color=0 space=0 session=0 instance=0"
        $lines += "$info OpenXR cleanup $drain"
        if ($mode -eq 'change') { $lines += 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable' }
        $lines += "OPENXR_PROBE_CLEANUP $drain"
        $lines += $result
        $reader = "$PSScriptRoot\Read-UnityOpenXRLocal.ps1"
        [IO.File]::WriteAllLines($log, $lines)
        if (!(& $reader -Log $log -ExitCode 0 -Mode $mode).passed) { throw "Valid $mode receipt refused" }
        if ((& $reader -Log $log -ExitCode 1 -Mode $mode).passed) { throw 'Nonzero exit accepted' }
        for ($i = 0; $i -lt $lines.Count; $i++) {
            [IO.File]::WriteAllLines($log, [string[]]($lines[ @(0..($lines.Count-1) | Where-Object {$_ -ne $i}) ]))
            if ((& $reader -Log $log -ExitCode 0 -Mode $mode).passed) { throw "Accepted missing event $i" }
        }
        [IO.File]::WriteAllLines($log, [string[]]($lines -replace 'generation=2','generation=1' -replace 'reason=13','reason=9'))
        if ((& $reader -Log $log -ExitCode 0 -Mode $mode).passed) { throw 'Accepted stale identity or wrong refusal' }
    }
    'LOCAL replay accepted both cases and rejected altered evidence.'
} finally { Remove-Item -LiteralPath $log }
