$ErrorActionPreference = 'Stop'
$work = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))
$oracle = Join-Path $PSScriptRoot 'ReadWestConfirmJitter.ps1'

function Assert-Rejected([string[]]$Rows, [string]$Name, [int]$Profile) {
    $path = Join-Path $work.FullName "$Name-$Profile.log"
    $Rows | Set-Content -LiteralPath $path -Encoding Ascii
    try { & $oracle -Log $path -Profile $Profile | Out-Null }
    catch {
        if ($_.Exception.Message -match '^(Unexpected|Incomplete|Extra) West/Confirm') { return }
        throw
    }
    throw "Oracle accepted $Name for profile $Profile."
}

try {
    $output = @(& "$PSScriptRoot/../../scripts/Test-OpenXRActionHost.ps1" -ConfirmOnly)
    foreach ($profile in 1,2) {
        $rows = @($output | Where-Object { $_ -like "WEST_CONFIRM profile=$profile *" })
        $path = Join-Path $work.FullName "profile-$profile.log"
        $rows | Set-Content -LiteralPath $path -Encoding Ascii
        & $oracle -Log $path -Profile $profile
        $unityPath = Join-Path $work.FullName "unity-$profile.log"
        $rows | ForEach-Object { $_ + ' ' } | Set-Content -LiteralPath $unityPath -Encoding Ascii
        & $oracle -Log $unityPath -Profile $profile | Out-Null

        Assert-Rejected $rows[0..15] 'truncated' $profile
        Assert-Rejected ($rows + $rows[-1]) 'duplicate' $profile
        Assert-Rejected $rows.Replace('frame=10 phase=Sample source=OpenXR device=0 west=0 confirm=0',
            'frame=10 phase=Sample source=OpenXR device=0 west=0 confirm=1') 'early-repress' $profile
        Assert-Rejected $rows.Replace('phase=Cancelled', 'phase=Sample') 'ordinary-release' $profile
        Assert-Rejected $rows.Replace('generation=2 frame=19', 'generation=2 frame=16') 'held-reconnect' $profile
        Assert-Rejected $rows.Replace('source=OpenXR device=0', 'source=Gamepad device=1') 'wrong-source' $profile
    }
    Write-Output 'PASS 12 West/Confirm oracle refusal controls'
} finally {
    $target = (Resolve-Path -LiteralPath $work.FullName).Path
    $temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
    if ((Split-Path -Parent $target) -ne $temp.TrimEnd('\','/') -or
        (Split-Path -Leaf $target) -ne $work.Name) { throw 'Unexpected West/Confirm test directory.' }
    Remove-Item -LiteralPath $target -Recurse -Force
}
