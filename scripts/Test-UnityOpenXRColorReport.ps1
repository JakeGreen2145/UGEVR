$ErrorActionPreference = 'Stop'
$log = [IO.Path]::GetTempFileName()
$archive = 'A' * 64
$root = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$info = '[Info   :Unity VR injector proof of concept]'
$err = '[Error  :Unity VR injector proof of concept]'
function Read-ColorFixture([string[]]$lines, [int]$code=0) {
    [IO.File]::WriteAllLines($log, $lines)
    & "$PSScriptRoot\Read-UnityOpenXRColor.ps1" -Log $log -ExitCode $code -ColorSpace $space -Offer $offer
}
try {
    foreach ($space in 'Linear','Gamma') {
        $dir = (New-Item -ItemType Directory -Path (Join-Path $root $space) -Force).FullName
        $receipt = [ordered]@{evidence='controlled-unity-scripted-openxr-color'; space=$space
            archiveSha256=$archive; passed=$true; cases=@(); logs=[ordered]@{}}
        foreach ($offer in 28,29,91,87) {
            $trace = @("$info OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.")
            if ($offer -eq 87) {
                $status = 'tick=1 failedCall=none loaderError=0 failure=-26 restart=Session reason=15 outcome=Inactive finished=0'
                $cleanup = "phase=Drained $status color=-2147483648 space=-2147483648 session=0 instance=0"
                $trace += "$err OpenXR stopped. System.InvalidOperationException: OpenXR restart refused. Restart the player. phase=Failed $status"
                $trace += "$info OpenXR cleanup $cleanup"
                $sample = 'selected=0 left=00000000 right=00000000'
                $end = 'pairs=0 time=0 passes=3'
            } else {
                $cleanup = 'phase=Drained tick=10 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=10 color=0 space=0 session=0 instance=0'
                $trace += "$info OpenXR cleanup $cleanup"
                $trace += 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable'
                $sample = switch ($offer) {
                    28 { 'selected=28 left=2080C049 right=A04060B5' }
                    29 { if ($space -eq 'Gamma') { 'selected=29 left=2080C049 right=A04060B5' }
                         else { 'selected=29 left=63BCE149 right=CF89A5B5' } }
                    91 { if ($space -eq 'Gamma') { 'selected=91 left=C0802049 right=6040A0B5' }
                         else { 'selected=91 left=E1BC6349 right=A589CFB5' } }
                }
                $end = 'pairs=8 time=88888888 passes=11'
            }
            $trace += "OPENXR_PROBE_CLEANUP $cleanup"
            $trace += "OPENXR_PROBE_COLOR space=$space offer=$offer $sample openvr=absent"
            $trace += "OPENXR_PROBE_OK $end"
            $report = Read-ColorFixture $trace
            if (!$report.passed) { throw "Rejected $space $offer $($report.failure)" }
            $name = "player-$offer.log"
            $caseLog = Join-Path $dir $name
            Copy-Item -LiteralPath $log -Destination $caseLog
            $receipt.logs[$name] = (Get-FileHash -LiteralPath $caseLog).Hash
            $receipt.cases += $report
            if ($space -eq 'Gamma' -and $offer -in 29,91) {
                foreach ($bad in '63BCE149','E1BC6349','2081C049','C0812049',$sample.Split('=')[-1]) {
                    $edited = $trace.Clone()
                    $edited[4] = $edited[4] -replace 'left=.{8}',"left=$bad"
                    if ((Read-ColorFixture $edited).passed) { throw "Accepted altered Gamma $offer $bad" }
                }
            }
            if ((& "$PSScriptRoot\Read-UnityOpenXRProbe.ps1" -Log $log -ExitCode 0 -Injected).passed) {
                throw 'Color trace accepted as baseline'
            }
            foreach ($i in 0..5) {
                $partial = $trace[@(0..5 | Where-Object { $_ -ne $i })]
                if ((Read-ColorFixture $partial).passed) { throw "Accepted missing event $i" }
            }
            foreach ($change in @(@(3,'session=0','session=-1'),@(4,"space=$space",'space=Unknown'),
                @(4,'selected=','selected=1'),@(4,' right=',' right=FF'),@(4,' openvr=absent',' openvr=loaded'),
                @(5,'time=','time=1'))) {
                $edited = $trace.Clone()
                $edited[$change[0]] = $edited[$change[0]].Replace($change[1],$change[2])
                if ((Read-ColorFixture $edited).passed) { throw "Accepted mutation $change" }
            }
            foreach ($pattern in '(left=)..','(right=......)..') {
                $edited = $trace.Clone()
                $edited[4] = $edited[4] -replace $pattern,'${1}FF'
                if ((Read-ColorFixture $edited).passed) { throw "Accepted incorrect color $pattern" }
            }
            if ((Read-ColorFixture $trace 1).passed -or (Read-ColorFixture ($trace + $trace[4])).passed) {
                throw 'Bad exit or duplicate record accepted'
            }
        }
        $receipt | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $dir 'result.json')
    }
    $replay = "$PSScriptRoot\Replay-UnityOpenXRColor.ps1"
    $linear = Join-Path $root 'Linear\result.json'
    $gamma = Join-Path $root 'Gamma\result.json'
    $matrix = & $replay -LinearReceipt $linear -GammaReceipt $gamma -ArchiveSha256 $archive
    if ($matrix.Linear.Count -ne 4 -or $matrix.Gamma.Count -ne 4) { throw 'Incomplete replay' }
    Add-Content -LiteralPath (Join-Path $root 'Linear\player-28.log') -Value 'Different run'
    $rejected = $false
    try { & $replay -LinearReceipt $linear -GammaReceipt $gamma -ArchiveSha256 $archive | Out-Null }
    catch { $rejected = $_.Exception.Message -match 'Invalid Linear log hash' }
    if (!$rejected) { throw 'Changed log accepted' }
    'Color report passed all eight cases and rejection controls.'
} finally {
    Remove-Item -LiteralPath $log -Force
    foreach ($space in 'Linear','Gamma') {
        $dir = Join-Path $root $space
        if (Test-Path -LiteralPath $dir) {
            foreach ($file in Get-ChildItem -LiteralPath $dir -File) { Remove-Item -LiteralPath $file.FullName }
            Remove-Item -LiteralPath $dir
        }
    }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root }
}
