param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ArchiveSha256,
    [Parameter(Mandatory)][ValidateSet('off','recenter','close','loss','epoch')][string]$Scenario
)
$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path -LiteralPath $Project).ProviderPath
$Archive = (Resolve-Path -LiteralPath $Archive).ProviderPath
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
. "$PSScriptRoot\SimulatorPreflight.ps1"
. "$PSScriptRoot\PanelMotion.ps1"
foreach ($name in @('UGEVR_SESSION_ID','UGEVR_SESSION_DIRECTORY')) {
    if ([Environment]::GetEnvironmentVariable($name)) { throw "Run from a shell without $name" }
}
$overrides = @{ Paths=$env:VR_PATHREG_OVERRIDE; Config=$env:VR_CONFIG_PATH
                Logs=$env:VR_LOG_PATH; Runtime=$env:VR_OVERRIDE }
$isolated = Get-PanelSimulatorConfig $repo $overrides
$attempt = Join-Path $Project ("attempt-$Scenario-"+[Guid]::NewGuid().ToString('N'))
Write-Output $attempt
& python -B "$PSScriptRoot\stage.py" $Project $Archive $ArchiveSha256 $attempt $Scenario
if ($LASTEXITCODE -ne 0) { throw 'Fixture or trusted distribution staging failed.' }
$previous = $env:UGEVR_PANEL_VALIDATION
$lock = New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$owned = $false
$process = $null
$motionWritten = $false
try {
    try { $owned = $lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (!$owned) { throw 'Another simulator replay holds the runtime lock.' }
    Confirm-PanelSimulator $repo $isolated $attempt
    $posePath = Assert-PanelMotionTarget $repo $isolated $attempt
    $relativePose = 'diagnostics/test-hmd-driver/pose.txt'
    $committedPose = & git -C $repo rev-parse "HEAD:$relativePose"
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the committed simulator pose.' }
    $workingPose = & git -C $repo hash-object "--path=$relativePose" -- $posePath
    if ($LASTEXITCODE -ne 0 -or $workingPose -cne $committedPose) {
        throw 'Simulator pose differs from this checkout. Recover the interrupted attempt before replay.'
    }
    if ($Scenario -eq 'recenter') {
        $originalPose = [IO.File]::ReadAllBytes($posePath)
        $movedPose = Get-PanelMovedPose $originalPose
        $motionJournal = Join-Path $attempt 'simulator-motion.json'
    }
    $env:UGEVR_PANEL_VALIDATION = $Scenario
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath "$attempt\PanelValidation.exe" -WorkingDirectory $attempt -PassThru -ArgumentList @(
        '-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480',
        '-logFile',('"' + "$attempt\player.log" + '"'))
    while (!$process.WaitForExit(100) -and $elapsed.ElapsedMilliseconds -lt 65000) {
        $playerLog = Join-Path $attempt 'player.log'
        if ($Scenario -eq 'recenter' -and !$motionWritten -and
            (Test-Path -LiteralPath $playerLog) -and
            (Select-String -LiteralPath $playerLog -Pattern '^PANEL_MOVE translate head' -Quiet)) {
            $target = Assert-PanelMotionTarget $repo $isolated $attempt
            if ($target -ne $posePath -or [Convert]::ToBase64String([IO.File]::ReadAllBytes($target)) -ne
                [Convert]::ToBase64String($originalPose)) { throw 'Simulator pose file changed before motion.' }
            Save-PanelMotionJournal $target $motionJournal $originalPose ([Text.Encoding]::ASCII.GetBytes($movedPose)) $elapsed.ElapsedMilliseconds
            $motionWritten = $true
            Update-PanelPoseFromJournal $target $motionJournal
        }
    }
    $timedOut = !$process.HasExited
    if ($timedOut) {
        $process.Kill()
        if (!$process.WaitForExit(5000)) { throw "Owned player PID $($process.Id) did not exit" }
    }
    @{scenario=$Scenario;exit=$process.ExitCode;timedOut=$timedOut;elapsedMs=$elapsed.ElapsedMilliseconds;pid=$process.Id} |
        ConvertTo-Json | Set-Content -Encoding ASCII "$attempt\exit.json"
    $isolation = Get-Content -LiteralPath (Join-Path $attempt 'simulator-isolation.json') -Raw | ConvertFrom-Json
    $finalConfig = Get-PanelSimulatorConfig $repo $overrides
    Assert-PanelConfigContinuity $isolated $finalConfig
    Invoke-PanelDriverAudit $repo $finalConfig $isolation.serverPid |
        ConvertTo-Json -Depth 10 | Set-Content -Encoding UTF8 (Join-Path $attempt 'simulator-final-driver-audit.json')
} finally {
    try {
        if ($process -and !$process.HasExited) {
            $process.Kill()
            if (!$process.WaitForExit(5000)) { throw "Owned player PID $($process.Id) did not exit" }
        }
    } finally {
        try {
            if ($motionWritten) {
                Update-PanelPoseFromJournal $posePath $motionJournal -Restore
                if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($posePath)) -ne
                    [Convert]::ToBase64String($originalPose)) { throw 'Simulator pose restoration did not match original bytes.' }
                [IO.File]::WriteAllText((Join-Path $attempt 'simulator-motion-restored.txt'),'original bytes restored')
            }
        } finally {
            $env:UGEVR_PANEL_VALIDATION = $previous
            if ($owned) { $lock.ReleaseMutex() }
            $lock.Dispose()
        }
    }
}
& python -B "$PSScriptRoot\verify.py" $attempt $Scenario
if ($LASTEXITCODE -ne 0) { throw "Validation failed. Preserve $attempt" }
