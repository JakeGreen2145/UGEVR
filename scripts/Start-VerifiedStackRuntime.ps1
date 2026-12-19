# Admit the private stack boot before the wrapper can attempt a client.
param([Parameter(Mandatory)][string]$RunDirectory)
$ErrorActionPreference = 'Stop'
$inventory = Join-Path $PSScriptRoot 'SmokeDriverInventory.ps1'
$refusalStop = Join-Path $PSScriptRoot 'Stop-RefusedTestHeadset.ps1'
foreach ($helper in $inventory,$refusalStop) {
    if (!(Test-Path -LiteralPath $helper -PathType Leaf)) { throw 'Missing shared SteamVR inventory or refusal helper.' }
}
$boot = @{}
try {
    & "$PSScriptRoot/Use-IsolatedTestHeadset.ps1" -CantedEyes -StartMonitorWithSlowShutdown -RefusalBoot $boot *>&1 |
        Out-File -LiteralPath "$RunDirectory/start.log" -Encoding UTF8
    if (!$boot.Key) { throw 'Missing private boot capability.' }
    $admission = & $inventory -RunDirectory $RunDirectory -Headset canted -Phase Admit -RefusalBoot $boot
    if ($admission -isnot [string] -or $admission -cnotmatch '^[a-f0-9]{64}$') {
        throw 'Expected a single verified stack admission hash.'
    }
    $admission
} catch {
    if ($boot.Key) {
        try {
            $shutdown = & $refusalStop -Boot $boot
            $shutdown | ConvertTo-Json -Depth 6 |
                Set-Content -LiteralPath "$RunDirectory/refusal-shutdown.json" -Encoding UTF8
        } catch {
            Write-Warning -WarningAction Continue "Pre-client refusal cleanup failed. Preserve the runtime for authorized recovery. $($_.Exception.Message)"
        }
    } else {
        Write-Warning -WarningAction Continue 'No private boot capability. Preserve any runtime for authorized recovery.'
    }
    throw
}
