# Match a single scheduled pair to the two manually rendered Unity targets.
function Read-SleepEyes([string]$line, [string]$prefix, [int]$pair, $previous) {
    if (!$line.StartsWith($prefix, [StringComparison]::Ordinal) -or
        $line.Substring($prefix.Length) -cnotmatch '^ unity=([1-9][0-9]{0,9}) left=(-?[1-9][0-9]{0,9}) right=(-?[1-9][0-9]{0,9}) eyes=([1-9][0-9]?) ?\z') {
        return
    }
    $unity = [long]$Matches[1]
    $left = [long]$Matches[2]
    $right = [long]$Matches[3]
    if ($unity -gt [int]::MaxValue -or $left -lt [int]::MinValue -or $left -gt [int]::MaxValue -or
        $right -lt [int]::MinValue -or $right -gt [int]::MaxValue -or $left -eq $right -or
        [int]$Matches[4] -ne 2*$pair) { return }
    if ($pair -gt 1 -and (!$previous -or $unity -le $previous.unity -or
        ($pair -eq 6 -and $unity - $previous.unity -lt 6))) { return }
    [ordered]@{ unity=$unity; left=$left; right=$right; eyes=2*$pair }
}
