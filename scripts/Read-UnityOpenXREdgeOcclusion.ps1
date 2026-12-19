param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][long]$LastDisplayTime)
$ErrorActionPreference = 'Stop'
$previous = $null
$pairs = @(foreach ($line in Get-Content -LiteralPath $Log) {
    if (!$line.StartsWith('OPENXR_EDGE_PAIR', [StringComparison]::Ordinal)) { continue }
    if ($line -cnotmatch '^OPENXR_EDGE_PAIR ([1-8]) ([1-9][0-9]{0,3}) ([1-9][0-9]{0,11}) ([0-9]{1,4}) ([1-9][0-9]{0,3}) ([1-9][0-9]{0,3}) ([0-3]) (2)\s*$') {
        throw "Malformed edge occlusion receipt: $line"
    }
    $pair = [ordered]@{
        pair=[int]$Matches[1]; nativeFrame=[int]$Matches[2]; displayTime=[long]$Matches[3]
        unityFrame=[int]$Matches[4]; updates=[int]$Matches[5]; polls=[int]$Matches[6]
        input=[int]$Matches[7]; eyeCallbacks=[int]$Matches[8]
    }
    if ($pair.updates -ne $pair.polls -or $pair.input -ne ($pair.polls - 1) % 4 -or
        $pair.displayTime % 11111111L -ne 0 -or
        (!$previous -and $pair.pair -ne 1) -or
        ($previous -and ($pair.pair -ne $previous.pair + 1 -or $pair.nativeFrame -le $previous.nativeFrame -or
            $pair.displayTime -le $previous.displayTime -or $pair.unityFrame -le $previous.unityFrame -or
            $pair.updates - $previous.updates -ne $pair.unityFrame - $previous.unityFrame))) {
        throw "Inconsistent edge occlusion receipt for pair $($pair.pair)"
    }
    $pair
    $previous = $pair
})
if ($pairs.Count -ne 8 -or $previous.displayTime -ne $LastDisplayTime) {
    throw 'Missing edge occlusion receipts for the completed run'
}
if (@($pairs | ForEach-Object { $_.input } | Sort-Object -Unique).Count -lt 2) {
    throw 'Captured pairs did not exercise moving occlusion'
}
$pairs
