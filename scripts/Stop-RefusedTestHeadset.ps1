# Only the original dedicated shell can consume the one-use startup capability.
# Never use after a game, probe or other client has been launched.
param([Parameter(Mandatory)][hashtable]$Boot)
$ErrorActionPreference = 'Stop'
if ($Boot.Key -cnotmatch '^UGEVR\.Refusal\.[a-f0-9]{32}$') { throw 'Missing boot token.' }
$owned = [AppDomain]::CurrentDomain.GetData($Boot.Key)
[AppDomain]::CurrentDomain.SetData($Boot.Key,$null)
if (!$owned) { throw 'Unknown or spent boot token.' }
. "$PSScriptRoot/RefusedHeadset.ps1"
Invoke-BootShutdown $owned
