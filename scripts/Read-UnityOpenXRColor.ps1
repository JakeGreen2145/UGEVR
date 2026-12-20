# Replay a single standalone color run against the caller's requested case.
param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][int]$ExitCode,
    [Parameter(Mandatory)][ValidateSet('Linear','Gamma')][string]$ColorSpace,
    [Parameter(Mandatory)][ValidateSet(28,29,91,87)][int]$Offer)
$ErrorActionPreference = 'Stop'
$refuse = $Offer -eq 87
$report = [ordered]@{
    passed=$false; exitCode=$ExitCode; failure=$null; space=$ColorSpace; offer=$Offer
    selected=$null; left=$null; right=$null; cleanup=$null; pairs=$null; passes=$null
}
$events = @('Info OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.')
if ($refuse) {
    $status = 'tick=1 failedCall=none loaderError=0 failure=-26 restart=Session reason=15 outcome=Inactive finished=0'
    $drain = "phase=Drained $status color=-2147483648 space=-2147483648 session=0 instance=0"
    $events += "Error OpenXR stopped. System.InvalidOperationException: OpenXR restart refused. Restart the player. phase=Failed $status"
    $events += "Info OpenXR cleanup $drain"
    $selected = 0
    $pairs = 0
} else {
    $drain = 'phase=Drained tick=10 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=10 color=0 space=0 session=0 instance=0'
    $events += "Info OpenXR cleanup $drain"
    $events += 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable'
    $selected = $Offer
    $pairs = 8
}
$events += "OPENXR_PROBE_CLEANUP $drain"
$index = 0
try {
    foreach ($raw in [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Log).ProviderPath)) {
        $line = $raw.TrimEnd()
        if ($line -cmatch '^\[(Info|Error)\s*:Unity VR injector proof of concept\] (.+)$') {
            $line = $Matches[1] + ' ' + $Matches[2]
        } elseif ($line -cnotmatch '^(OPENXR_PROBE_|Shader error|\S*Exception:)') { continue }
        if ($index -lt $events.Count -and $line -ceq $events[$index]) {
            if ($index -eq 3) { $report.cleanup = $drain }
        } elseif ($index -eq 4 -and $line -cmatch "^OPENXR_PROBE_COLOR space=$ColorSpace offer=$Offer selected=$selected left=([A-F0-9]{8}) right=([A-F0-9]{8}) openvr=absent$") {
            $report.selected = $selected
            $report.left = $Matches[1]
            $report.right = $Matches[2]
            # Raw storage order, independent of the native receipt's pair count.
            $expected = switch ($selected) {
                0  { 0,0,0,0,0,0,0,0 }
                28 { 32,128,192,73,160,64,96,181 }
                29 { if ($ColorSpace -eq 'Gamma') { 32,128,192,73,160,64,96,181 } else { 99,188,225,73,208,137,165,181 } }
                91 { if ($ColorSpace -eq 'Gamma') { 192,128,32,73,96,64,160,181 } else { 225,188,99,73,165,137,208,181 } }
            }
            $bytes = $report.left + $report.right
            foreach ($i in 0..7) {
                $limit = [int](($ColorSpace -eq 'Linear') -and ($selected -in 29,91) -and ($i % 4 -ne 3))
                if ([Math]::Abs([Convert]::ToInt32($bytes.Substring(2*$i,2),16) - $expected[$i]) -gt $limit) {
                    throw "Unexpected marker byte $i in $bytes"
                }
            }
        } elseif ($index -eq 5 -and $line -cmatch "^OPENXR_PROBE_OK pairs=$pairs time=$($pairs*11111111) passes=([1-9][0-9]{0,2})$" -and
            [int]$Matches[1] -ge ($pairs + 2) -and [int]$Matches[1] -le 360) {
            $report.pairs = $pairs
            $report.passes = [int]$Matches[1]
        } else { throw "Unexpected color event $index. $line" }
        ++$index
    }
    if ($index -ne 6) { throw "Incomplete color evidence after $index events" }
    if ($ExitCode) { throw "Player exit $ExitCode" }
    $report.passed = $true
} catch { $report.failure = $_.Exception.Message }
$report
