param([Parameter(Mandatory)][hashtable]$Boot,[Parameter(Mandatory)]$Readback)
$ErrorActionPreference='Stop'
if ($Boot.Key -cnotmatch '^UGEVR\.Refusal\.[a-f0-9]{32}$') { throw 'Missing boot token.' }
$owned=[AppDomain]::CurrentDomain.GetData($Boot.Key)
[AppDomain]::CurrentDomain.SetData($Boot.Key,$null)
if (!$owned -or !$owned.ReadbackAttempted -or ![object]::ReferenceEquals($owned.ProfileReadback,$Readback)) {
    throw 'Missing or spent one-shot shutdown proof.'
}
. "$PSScriptRoot/RefusedHeadset.ps1"
try {
    Write-BootOwnership $owned
    $result=Invoke-BootShutdown $owned
    $result | Add-Member NoteProperty RecoveredMonitor $false
    return $result
} catch {
    $failure=$_
    try { Write-BootOwnership $owned $failure.Exception.Message }
    catch { throw "Cleanup failed ($($failure.Exception.Message)). Cannot retain ownership evidence: $($_.Exception.Message)" }
    throw $failure
}
