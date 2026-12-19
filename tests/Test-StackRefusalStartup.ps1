# Offline only. Run the stack admission helper against local stubs.
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('ugevr-start-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$helper = Join-Path $root 'Start-VerifiedStackRuntime.ps1'
Copy-Item -LiteralPath "$PSScriptRoot/../scripts/Start-VerifiedStackRuntime.ps1" -Destination $helper
@'
param([switch]$CantedEyes,[switch]$StartMonitorWithSlowShutdown,[hashtable]$RefusalBoot)
Add-Content -LiteralPath "$PSScriptRoot/order.txt" 'startup'
if (!$CantedEyes -or !$StartMonitorWithSlowShutdown -or $RefusalBoot.Count) { throw 'Incorrect boot contract' }
if ($mode -eq 'missing') { throw 'Startup refused before token' }
$RefusalBoot.Key = 'synthetic'
$RefusalBoot.Shell = $PID
if ($mode -eq 'partial') { throw 'Partial startup refused' }
Write-Output 'synthetic private startup'
'@ | Set-Content -LiteralPath "$root/Use-IsolatedTestHeadset.ps1"
@'
param([string]$RunDirectory,[string]$Headset,[string]$Phase,[hashtable]$RefusalBoot)
Add-Content -LiteralPath "$PSScriptRoot/order.txt" 'admit'
if ($Headset -ne 'canted' -or $Phase -ne 'Admit' -or $RefusalBoot.Key -ne 'synthetic' -or
    $RefusalBoot.Shell -ne $PID -or !(Test-Path -LiteralPath "$RunDirectory/start.log")) { throw 'Missing same-shell startup proof' }
if ($mode -eq 'bad-hash') { return 'invalid result' }
if ($mode -ne 'admitted') { throw 'Inventory refused' }
'a' * 64
'@ | Set-Content -LiteralPath "$root/SmokeDriverInventory.ps1"
@'
param([hashtable]$Boot)
Add-Content -LiteralPath "$PSScriptRoot/order.txt" 'refusal-stop'
if ($Boot.Key -ne 'synthetic' -or $Boot.Shell -ne $PID) { throw 'Wrong token' }
if ($mode -eq 'recovery-refused') { throw 'Refusal cleanup could not verify ownership' }
[pscustomobject]@{GracefulExit=$true}
'@ | Set-Content -LiteralPath "$root/Stop-RefusedTestHeadset.ps1"

$cases = @(
    @{Mode='missing'; Order='startup'; Error='Startup refused before token'; Receipt=$false},
    @{Mode='partial'; Order='startup,refusal-stop'; Error='Partial startup refused'; Receipt=$true},
    @{Mode='refused'; Order='startup,admit,refusal-stop'; Error='Inventory refused'; Receipt=$true},
    @{Mode='bad-hash'; Order='startup,admit,refusal-stop'; Error='Expected a single verified stack admission hash.'; Receipt=$true},
    @{Mode='recovery-refused'; Order='startup,admit,refusal-stop'; Error='Inventory refused'; Receipt=$false},
    @{Mode='admitted'; Order='startup,admit'; Error=$null; Receipt=$false}
)
foreach ($case in $cases) {
    $mode = $case.Mode
    $runDirectory = Join-Path $root $mode
    New-Item -ItemType Directory -Path $runDirectory | Out-Null
    Set-Content -LiteralPath "$root/order.txt" -Value '' -NoNewline
    $failure = $null
    $hash = $null
    try { $hash = & $helper -RunDirectory $runDirectory } catch { $failure = $_.Exception.Message }
    if ($failure -ne $case.Error) { throw "Wrong original failure for $mode. Observed $failure" }
    if (!$failure -and $hash -ne ('a' * 64)) { throw 'Successful admission lost its hash.' }
    if (((Get-Content -LiteralPath "$root/order.txt") -join ',') -ne $case.Order) { throw "Unexpected order for $mode" }
    $receipt = Join-Path $runDirectory 'refusal-shutdown.json'
    if ((Test-Path -LiteralPath $receipt) -ne $case.Receipt) { throw "Unexpected receipt for $mode" }
    if ($case.Receipt -and (Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json).GracefulExit -ne $true) {
        throw "Wrong refusal shutdown receipt for $mode"
    }
}
Write-Output 'PASS private stack startup and refusal cleanup order'
