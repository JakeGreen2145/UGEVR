# Offline call-order check. The real startup, shutdown and probe tools are never invoked.
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('ugevr-stop-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$helper = Join-Path $root 'Stop-VerifiedStackRuntime.ps1'
Copy-Item -LiteralPath "$PSScriptRoot/../scripts/Stop-VerifiedStackRuntime.ps1" -Destination $helper
@"
param([string]`$RunDirectory,[string]`$Headset,[string]`$Phase,[string]`$ExpectedHash)
if (`$Phase -ne 'Check') { throw 'Expected Check' }
Add-Content -LiteralPath "`$PSScriptRoot/order.txt" 'check'
if (`$ExpectedHash -eq ('f' * 64)) { throw 'Simulated inventory refusal' }
"@ | Set-Content -LiteralPath "$root/SmokeDriverInventory.ps1"
@"
param([int]`$ServerTimeoutSeconds)
Add-Content -LiteralPath "`$PSScriptRoot/order.txt" 'stop'
"@ | Set-Content -LiteralPath "$root/Stop-IsolatedTestHeadset.ps1"

function Assert-Refusal($Hash, $Message) {
    try { & $helper -RunDirectory $root -AdmissionHash $Hash }
    catch {
        if ($_.Exception.Message -like "$Message*") { return }
        throw
    }
    throw 'Expected refusal.'
}

Assert-Refusal '' 'SteamVR inventory was not admitted'
if (Test-Path -LiteralPath "$root/order.txt") { throw 'Missing admission called a runtime helper.' }
Assert-Refusal ('f' * 64) 'SteamVR inventory recheck refused'
if ((Get-Content -LiteralPath "$root/order.txt" -Raw).Trim() -ne 'check') {
    throw 'Failed inventory check called shutdown.'
}
& $helper -RunDirectory $root -AdmissionHash ('a' * 64)
if (((Get-Content -LiteralPath "$root/order.txt") -join ',') -ne 'check,check,stop') {
    throw 'Verified shutdown did not check inventory first.'
}
Write-Output 'PASS stack refusal and verified shutdown order'
