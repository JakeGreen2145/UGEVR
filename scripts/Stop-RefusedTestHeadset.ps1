# Only the original dedicated shell can consume the one-use startup capability.
# Never use after a game, probe or other client has been launched.
param([Parameter(Mandatory)][hashtable]$Boot)
$ErrorActionPreference = 'Stop'
if ($Boot.Key -cnotmatch '^UGEVR\.Refusal\.[a-f0-9]{32}$') { throw 'Missing boot token.' }
$owned = [AppDomain]::CurrentDomain.GetData($Boot.Key)
[AppDomain]::CurrentDomain.SetData($Boot.Key,$null)
if (!$owned -or $owned.ReadbackAttempted) { throw 'Unknown or spent pre-client boot token.' }
. "$PSScriptRoot/RefusedHeadset.ps1"
try {
    Write-BootOwnership $owned
    Invoke-BootShutdown $owned
} catch {
    $failure = $_
    try { Write-BootOwnership $owned $failure.Exception.Message }
    catch { throw "Cleanup failed ($($failure.Exception.Message)). Cannot retain ownership evidence: $($_.Exception.Message)" }
    throw $failure
}
