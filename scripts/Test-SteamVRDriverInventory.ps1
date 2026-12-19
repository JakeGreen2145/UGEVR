$ErrorActionPreference = 'Stop'
$base = Join-Path ([IO.Path]::GetTempPath()) ('openvr-' + [guid]::NewGuid().ToString('N'))
$config = Join-Path $base 'config'
$logs = Join-Path $base 'logs'
$log = Join-Path $logs 'vrserver.txt'
$checker = Join-Path $PSScriptRoot 'Assert-SteamVRDriverInventory.ps1'
$driver = 'C:\fixture\driver\bin\win64\driver_unityvrtest.dll'
$argsForAudit = @{Log=$log; ServerPid=9208; Config=$config; Runtime='C:\SteamVR'; Driver=$driver}
$prefix = 'Fri Dec 18 2026 22:09:47.967 [Info] - '
$records = @(
    "$prefix vrserver 2.19.7 startup with PID=9208, config=$config, runtime=C:\SteamVR, arch=win64"
    "$prefix Driver 'unityvrtest' started activation of tracked device with serial number 'unityvr-diagnostic-simulated-hmd-001'"
    "$prefix Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from $driver"
    "$prefix Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001"
) -replace ' -  ',' - '
function Assert-InventoryRejected([string[]]$Lines) {
    [IO.File]::WriteAllLines($log, $Lines)
    try { & $checker @argsForAudit | Out-Null } catch { return }
    throw "Unexpected inventory acceptance. $Lines"
}
New-Item -ItemType Directory -Path $config,$logs | Out-Null
try {
    [IO.File]::WriteAllLines($log, $records)
    $snapshot = & $checker @argsForAudit
    if ($snapshot.serverVersion -cne '2.19.7') { throw 'Missing or wrong server version' }
    Assert-InventoryRejected ($records -replace '2\.19\.7 startup','2.19.8 startup')
    if ($snapshot.loadedDrivers.Count -ne 1 -or $snapshot.openXRBindingVerified) { throw 'Wrong inventory' }
    Assert-InventoryRejected ($records + $records[2].Replace('unityvrtest','SlimeVR'))
    Assert-InventoryRejected ($records + $records[2])
    Assert-InventoryRejected ($records + $records[0])
    Assert-InventoryRejected ($records + 'Loaded server driver ???')
    Assert-InventoryRejected ($records -replace 'PID=9208','PID=9209')
    Assert-InventoryRejected ($records -replace 'hmd-001','hmd-002')
    Assert-InventoryRejected ($records -replace 'fixture','other')
    Assert-InventoryRejected $records[0,1,3]
    $closed = $records + ($prefix + '[vrserver] Graceful exit')
    Assert-InventoryRejected $closed
    $argsForAudit.RequireExit = $true
    $argsForAudit.ExpectedSha256 = $snapshot.logSha256
    Assert-InventoryRejected $closed
    $argsForAudit.ExpectedSha256 = (Get-FileHash -LiteralPath $log).Hash
    if (!(& $checker @argsForAudit).gracefulExit) { throw 'Missing graceful exit' }
    'PASS private server inventory and refusal cases'
} finally {
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
    foreach ($dir in $logs,$config,$base) { Remove-Item -LiteralPath $dir }
}
