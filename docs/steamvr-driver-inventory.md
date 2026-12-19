# Private SteamVR server log audit

Use the independent read-only audit alongside the caller's process,
private registry, settings, driver hash and probe checks. Supply the expected
values from the authenticated session record. Never infer those values from
the log under test. The script reads only the supplied local paths.

~~~powershell
$session = @{
    Log = $privateServerLog
    ServerPid = $expectedServerPid
    Config = $privateConfigDirectory
    Runtime = $steamVrRoot
    Driver = $expectedTestDriverDll
}
$snapshot = & ./scripts/Assert-SteamVRDriverInventory.ps1 @session
$completed = & ./scripts/Assert-SteamVRDriverInventory.ps1 @session -RequireExit -ExpectedSha256 $retainedServerLogHash
~~~

The first form checks a snapshot before client admission. The second checks
the complete log after graceful shutdown. Each throws on refusal. Bind
the returned serverVersion, serverPid, config, runtime, driverPath, log, logSha256, serial,
loadedDrivers and gracefulExit to the same run and profile. Require an
independently retained full log digest for replay. A snapshot cannot
predict later loads. Keep the full log check even after a passing snapshot.

The accepted log vocabulary is scoped to the observed Windows x64 SteamVR
2.19.7 records and one unityvrtest provider. Missing or additional provider
records, mismatched HMD identity, duplicate startup and ambiguous shutdown
fail the audit. The checker reports openXRBindingVerified=false because
log evidence alone cannot enforce a client's future server selection.

## Retained refusal

The #49 panel attempt with PID 9208 stopped at the original settings hash
guard before the player launched. Its server log SHA256 was
77a773f74da0fe3c33e201d0196dbad3c8e6e847b64df5d12221b9945f50e1c0.
The simulated HMD became active at 22:09:47.967. The log also records
SlimeVR loading at 22:09:48.085. Replaying that digest refuses both
load records together. This preserves the earlier staging failure.

Run scripts/Test-SteamVRDriverInventory.ps1 for offline fixtures. A passing
inventory alone confers no startup authorization.
