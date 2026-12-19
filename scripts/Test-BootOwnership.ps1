# Isolated receipt test. Only the serializer and stop wrapper are copied.
$ErrorActionPreference='Stop'
. "$PSScriptRoot/RefusedHeadset.ps1"
$root=Join-Path ([IO.Path]::GetTempPath()) ('receipt-'+[guid]::NewGuid().ToString('N'))
$scripts=Join-Path $root 'scripts'
$folder=Join-Path $root ('evidence\openvr-'+[guid]::NewGuid().ToString('N'))
$token=@{Key='UGEVR.Refusal.'+[guid]::NewGuid().ToString('N')}
try {
    $null=New-Item -ItemType Directory -Path $scripts,$folder
    Copy-Item -LiteralPath "$PSScriptRoot/Stop-RefusedTestHeadset.ps1" -Destination $scripts
    $body='function Write-BootOwnership {' + (Get-Command Write-BootOwnership).Definition + '}' + [Environment]::NewLine
    $body+='function Invoke-BootShutdown($Boot) {
        $Boot.Observed=@(@{Name="steamwebhelper";Id=33;ParentId=22;Ticks=600000000000000001L})
        $Boot.ObservedLogHash="log-hash"
        $Boot.CleanupSnapshots=@(
            @{processes=@(@{Id=33;Ticks=600000000000000001L});logSha256="first";logByteCount=10}
            @{processes=$Boot.Observed;logSha256="log-hash";logByteCount=20}
        )
        $Boot.PreQuitLog=@{capturedUtc="observed";logSha256="third";logByteCount=30}
        throw "Unverified helper"
    }'
    [IO.File]::WriteAllText("$scripts\RefusedHeadset.ps1",$body)
    $owned=@{
        Policy=@{Paths="$folder\openvrpaths.vrpath";PathsHash='registry';BootstrapHash='bootstrap';DriverHash='dll'}
        MonitorId=10;MonitorTicks=600000000000000000L;Core=@(@{Id=11;ProcessName='vrserver'})
        Before=@(@{Name='steam';Id=22;Session=1;Sid='fixture'});Session=1;Sid='fixture'
        Log="$folder\logs\vrserver.txt";Secret='must-be-omitted'
    }
    [AppDomain]::CurrentDomain.SetData($token.Key,$owned)
    try { & "$scripts\Stop-RefusedTestHeadset.ps1" -Boot $token; throw 'Unexpected success' }
    catch { if ($_.Exception.Message -ne 'Unverified helper') { throw } }
    $pre=Get-Content "$folder\boot-ownership.json" -Raw | ConvertFrom-Json
    $json=Get-Content "$folder\boot-cleanup-refusal.json" -Raw
    $refusal=$json | ConvertFrom-Json
    if ([AppDomain]::CurrentDomain.GetData($token.Key) -or $pre.monitorId -ne 10 -or $pre.observed -or
        $json.Contains($token.Key) -or $json.Contains('must-be-omitted') -or $refusal.quitRequested -or
        $refusal.before[0].Id -ne 22 -or $refusal.observed[0].ParentId -ne 22 -or
        $refusal.observed[0].Ticks -ne 600000000000000001L -or $refusal.logSha256 -ne 'log-hash' -or
        $refusal.registrySha256 -ne 'registry' -or $refusal.refusal -ne 'Unverified helper' -or
        $refusal.cleanupSnapshots.Count -ne 2 -or $refusal.cleanupSnapshots[0].logSha256 -ne 'first' -or
        $refusal.cleanupSnapshots[0].logByteCount -ne 10 -or $refusal.cleanupSnapshots[0].processes[0].Id -ne 33 -or
        $refusal.cleanupSnapshots[1].logSha256 -ne 'log-hash' -or $refusal.cleanupSnapshots[1].logByteCount -ne 20 -or
        $refusal.preQuitLog.logSha256 -ne 'third' -or $refusal.preQuitLog.logByteCount -ne 30 -or
        $refusal.preQuitLog.capturedUtc -ne 'observed') {
        throw 'Incomplete or unsafe ownership receipt'
    }
    [AppDomain]::CurrentDomain.SetData($token.Key,$owned)
    try { & "$scripts\Stop-RefusedTestHeadset.ps1" -Boot $token; throw 'Unexpected success' }
    catch { if ($_.Exception.Message -notlike '*Cannot retain ownership evidence*') { throw } }
    if ((Get-Content "$folder\boot-cleanup-refusal.json" -Raw) -cne $json) { throw 'Existing refusal overwritten' }
    'PASS single-use token, pre-quit receipt, durable refusal, secret exclusion and no overwrite'
} finally {
    [AppDomain]::CurrentDomain.SetData($token.Key,$null)
    foreach ($file in "$scripts\Stop-RefusedTestHeadset.ps1","$scripts\RefusedHeadset.ps1",
        "$folder\boot-ownership.json","$folder\boot-cleanup-refusal.json") {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    foreach ($dir in $folder,"$root\evidence",$scripts,$root) { [IO.Directory]::Delete($dir) }
}
