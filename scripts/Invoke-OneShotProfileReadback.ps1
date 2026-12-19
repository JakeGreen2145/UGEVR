# Explicit one-shot diagnostic only. A timeout observes the original handle
# passively and returns no shutdown proof.
param(
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedImageSha256,
    [Parameter(Mandatory)][string]$Snapshot,
    [Parameter(Mandatory)][hashtable]$Boot
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/RefusedHeadset.ps1"
$owned=[AppDomain]::CurrentDomain.GetData($Boot.Key)
if (!$owned -or $owned.ReadbackAttempted) { throw 'Missing or spent one-shot boot capability' }
$before=Get-BootSnapshot $owned
$imageHash=(Get-FileHash -LiteralPath $Probe -Algorithm SHA256).Hash
if ($imageHash -ne $ExpectedImageSha256) { throw 'Pinned readback image changed before start' }
$owned.ReadbackAttempted=$true
$child=Start-Process -FilePath $Probe -WindowStyle Hidden -RedirectStandardOutput $Snapshot -PassThru
try {
    $processId=$child.Id
    $started=$child.StartTime.ToUniversalTime()
    if (!$child.WaitForExit(12000)) { throw "Readback timeout at PID $processId. Preserve the private session and observe only." }
    if ($child.ExitCode -ne 0) { throw "Readback exited $($child.ExitCode). Preserve the private session." }
    $exited=$child.ExitTime.ToUniversalTime()
    $data=Get-Content -LiteralPath $Snapshot -Raw | ConvertFrom-Json
    if ($data.valid -isnot [bool] -or !$data.valid -or $data.serial -cne 'unityvr-diagnostic-simulated-hmd-001' -or
        ($data.focusProcess -isnot [int] -and $data.focusProcess -isnot [long]) -or $data.focusProcess -ne 0 -or
        ($data.lastRenderer -isnot [int] -and $data.lastRenderer -isnot [long]) -or $data.lastRenderer -ne 0) {
        throw 'Expected one idle simulated readback with no scene focus or renderer.'
    }
    $sample=if ($data.timestamp -is [datetime] -and $data.timestamp.Kind -eq [DateTimeKind]::Utc) {
        $data.timestamp
    } elseif ($data.timestamp -is [string] -and $data.timestamp -cmatch '^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?)(?:Z|\+00:00)$') {
        [datetimeoffset]::Parse($data.timestamp,[cultureinfo]::InvariantCulture).UtcDateTime
    } else { throw 'Missing UTC readback timestamp' }
    if ($started.Ticks -lt $owned.MonitorTicks -or $sample -lt $started -or $sample -gt $exited -or $exited -le $started) {
        throw 'Readback sample outside the owned process lifetime'
    }
    $readback=[pscustomobject]@{Id=$processId;Path=[IO.Path]::GetFullPath($Probe);Ticks=$started.Ticks;ImageSha256=$imageHash
        SampleTicks=$sample.Ticks;ExitTicks=$exited.Ticks;StartedUtc=$started.ToString('o');ExitedUtc=$exited.ToString('o')
        BeforeLog=$before.Log}
    $owned.ProfileReadback=$readback
    $owned.Hashes[$readback.Path]=$imageHash
    # Require the exact completed client lifecycle before granting the stop route.
    $null=Get-BootSnapshot $owned
    return $readback
} catch {
    $owned.ProfileReadback=$null
    throw
} finally { $child.Dispose() }
