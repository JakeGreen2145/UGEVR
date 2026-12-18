# Recovery only. No game, runtime or controller launch.
param([Parameter(Mandatory)][ValidateSet('Firewatch','OuterWilds')][string]$Game,
      [Parameter(Mandatory)][ValidatePattern('^smoke-[a-f0-9]{32}$')][string]$Run)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/SmokeSaveIsolation.ps1"
$mutex=New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$owned=$false
try {
    try { $owned=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
    if(!$owned){throw 'A smoke scenario is active'}
    Invoke-SmokeSaveIsolation -Action restore -Game $Game -Run $Run | ConvertTo-Json -Compress
} finally {
    if($owned){$mutex.ReleaseMutex()}
    $mutex.Dispose()
}
