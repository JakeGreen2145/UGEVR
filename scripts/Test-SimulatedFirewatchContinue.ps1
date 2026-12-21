param(
    [Parameter(Mandatory)][string]$Controller,
    [Parameter(Mandatory)][string]$SessionDirectory,
    [Parameter(Mandatory)][string]$GameLog,
    [int]$HighlightedContinueFrame,
    [string]$HighlightedContinueSha256,
    [switch]$CheckRecenter,
    [switch]$TestTrackingLoss,
    [switch]$TestTrackingPause,
    [switch]$TestTrackingF8,
    [switch]$TestTrackingDisable,
    [switch]$MeasureTiming,
    [switch]$CaptureDesktop,
    [switch]$MeasureEyeTiming
)
# Run once to capture the selection. Inspect the left eye, then pass the verified
# frame number to continue. The caller owns launch, stop and evidence retention.
$ErrorActionPreference = 'Stop'
$timingOptions = @{}
if ($MeasureEyeTiming) {
    $MeasureTiming = $true
    $timingOptions.EyeTimingLog = $GameLog
}
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$images = Join-Path $session 'UnityVR-evidence'
$hands = Join-Path $PSScriptRoot 'Send-SimulatedHands.ps1'
$receipt = Get-Content -LiteralPath "$session/session.yaml" -Raw
if ($receipt -notmatch '(?m)^profile_game_id: "steam:383870"\s*$' -or
    $receipt -notmatch '(?m)^executable: ".*\\Firewatch\.exe"\s*$') {
    throw 'Expected a profiled Firewatch session'
}

function Save-MenuFrame($label){
    Start-Sleep -Milliseconds 900
    $prior = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json').Name
    [IO.File]::Open("$images/capture-request", [IO.FileMode]::CreateNew).Dispose()
    $deadline = (Get-Date).AddSeconds(12)
    do {
        Start-Sleep -Milliseconds 250
        $new = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json' |
            Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
    } until ($new.Count -gt 0 -or (Get-Date) -gt $deadline)
    if ($new.Count -ne 1) { throw "Expected one capture for $label" }
    $frame = Get-Content -LiteralPath $new[0].FullName -Raw | ConvertFrom-Json
    $frame.frame | Set-Content -LiteralPath "$session/$label.frame" -Encoding ascii
    Write-Output "$label frame $($frame.frame)"
}

function Wait-ControllerAdmission([int]$ResumeCount) {
    # Avoid stalling the camera's consecutive submissions with a capture while
    # the replacement controller is still waiting for neutral input.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $transition = 'status=complete resumeCount=0 reason=menu_confirm [^\r\n]*removeAttempts=1 cleanup=owned_resources_removed.*?CAMERA selected=LoadingCamera.*?CAMERA selected=ActualCamera'
    if ($ResumeCount -eq 2) {
        $transition = 'status=complete resumeCount=1 reason=session_disabled [^\r\n]*removeAttempts=1 cleanup=owned_resources_removed'
        if ($TestTrackingLoss -or $TestTrackingPause) { $transition=$transition.Replace('session_disabled','tracking_lost') }
    }
    $admission = "status=active resumeCount=$ResumeCount reason= neutralReads=3 [^\r\n]*cleanup=owned_active failureStage=none"
    do {
        $log = Get-Content -LiteralPath $GameLog -Raw
        if ($log -match 'source_refresh_expired|status=cleanup_unconfirmed|reason=game_lifecycle_end') {
            throw "Controller failed before admission $ResumeCount"
        }
        if ($log -match "(?s)$transition.*?$admission") { return }
        Start-Sleep -Milliseconds 200
    } while ($timer.Elapsed.TotalSeconds -lt 25)
    throw "Timed out waiting for controller admission $ResumeCount"
}

function Send-WorldPulse([string]$Label, [hashtable]$Options, [int]$Duration) {
    & $hands -SessionDirectory $session -Milliseconds $Duration @Options
    $state = [IO.File]::ReadAllText((Join-Path $env:VR_CONFIG_PATH 'hands.txt'))
    "$([DateTime]::UtcNow.ToString('o')) $Label $state" | Add-Content -LiteralPath "$session/pulses.txt" -Encoding ascii
    Start-Sleep -Milliseconds $Duration
    if ($Label -eq 'confirm') { Wait-ControllerAdmission 1 }
    Save-MenuFrame $Label
}

function Invoke-Checkpoint([string]$Label, [string[]]$Options) {
    $result = & $Controller @Options --session-dir $session
    $result | Set-Content -LiteralPath "$session/$Label.txt" -Encoding utf8
    if ($LASTEXITCODE -or ($Label -eq 'resumed' -and $result -notcontains 'rendering_active: "true"') -or
        ($Label -ne 'resumed' -and $result -notcontains 'operation_result: "acknowledged"')) {
        throw "Controller failed at $Label"
    }
}

if (!$PSBoundParameters.ContainsKey('HighlightedContinueFrame')) {
    if ($PSBoundParameters.ContainsKey('HighlightedContinueSha256')) { throw 'Expected the inspected frame number with its SHA-256' }
    if (Test-Path -LiteralPath "$session/pulses.txt") { throw 'Expected a fresh session' }
    Send-WorldPulse prime @{RightX=0.7} 690
    $frame = Get-Content -LiteralPath "$session/prime.frame"
    $leftEye = "$images/eye-0-$frame.png"
    $sha256 = (Get-FileHash -LiteralPath $leftEye -Algorithm SHA256).Hash
    Write-Output "Inspect $leftEye and verify Continue is still highlighted before proceeding."
    Write-Output "Inspected frame binding: -HighlightedContinueFrame $frame -HighlightedContinueSha256 $sha256"
    return
}

if ($HighlightedContinueFrame -le 0 -or
    $HighlightedContinueFrame -ne [int](Get-Content -LiteralPath "$session/prime.frame") -or
    !(Test-Path -LiteralPath "$images/eye-0-$HighlightedContinueFrame.png") -or
    @(Get-Content -LiteralPath "$session/pulses.txt").Count -ne 1) {
    throw 'Expected a single priming pulse and its inspected frame'
}
if ($HighlightedContinueSha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or
    (Get-FileHash -LiteralPath "$images/eye-0-$HighlightedContinueFrame.png" -Algorithm SHA256).Hash -ne $HighlightedContinueSha256) {
    throw 'Inspected Continue frame SHA-256 is missing or differs'
}
$prior = Get-Content -LiteralPath $GameLog -Raw
if ($prior -notmatch 'status=active resumeCount=0 ' -or $prior.Contains('reason=menu_confirm')) {
    throw 'Expected the initial controller admission'
}
Send-WorldPulse confirm @{A=$true} 520
if ($MeasureTiming) {
    & "$PSScriptRoot/Measure-SimulatedTiming.ps1" -SessionDirectory $session -Checkpoint continue @timingOptions
}
if ($CheckRecenter) {
    & "$PSScriptRoot/Test-SimulatedRecenter.ps1" -Controller $Controller -SessionDirectory $session
}
if ($CaptureDesktop) {
    & "$PSScriptRoot/Save-SimulatedDesktop.ps1" -SessionDirectory $session -Checkpoint active
}
if ($TestTrackingLoss -or $TestTrackingPause) {
    & "$PSScriptRoot/Test-SimulatedTrackingLoss.ps1" -SessionDirectory $session -ExpectPause:$TestTrackingPause -TestTrackingF8:$TestTrackingF8 -Controller $Controller -TestTrackingDisable:$TestTrackingDisable -GameLog $GameLog
}
if ($TestTrackingPause) {
    # Observe only. A second disable could hide an unsuccessful interruption.
    $revision=if ($TestTrackingDisable) {2} else {0}
    $off = & $Controller status --session-dir $session
    if ($LASTEXITCODE -or $off -notcontains 'gameplay_input_state: "disabled"' -or
        $off -notcontains ('acknowledged_revision: "'+$revision+'"')) { throw 'Expected disabled VR before enable' }
    $off | Set-Content -LiteralPath "$session/disabled.txt" -Encoding utf8
} else {
    Invoke-Checkpoint disabled @('disable','--timeout-seconds','12')
}
if ($CaptureDesktop) {
    Start-Sleep -Seconds 2
    & "$PSScriptRoot/Save-SimulatedDesktop.ps1" -SessionDirectory $session -Checkpoint disabled
}
$enableOptions=@('configure','--enabled','true','--recenter','yaw','--timeout-seconds','12')
# Older development archives only support waiting for rendering at launch.
$usage = & $Controller help
if ($LASTEXITCODE) { throw 'Cannot read controller capabilities' }
$waitForPair = $usage -match '^UGEVR configure .*--wait-for-render'
if ($waitForPair) { $enableOptions+=@('--wait-for-render','true') }
Invoke-Checkpoint enabled $enableOptions
if ($waitForPair) {
    $enabledReceipt = Get-Content -LiteralPath "$session/enabled.txt" -Raw
    if ($enabledReceipt -notmatch '(?m)^pairs_at_ack: "(\d+)"\s*$') { throw 'Missing acknowledged pair count' }
    $baseline = [uint64]$Matches[1]
    if ($enabledReceipt -notmatch '(?m)^submitted_pairs: "(\d+)"\s*$' -or [uint64]$Matches[1] -le $baseline) {
        throw 'Enable receipt did not establish a new submission'
    }
}
Wait-ControllerAdmission 2
Invoke-Checkpoint resumed @('status')
Save-MenuFrame resumed
if ($CaptureDesktop) {
    & "$PSScriptRoot/Save-SimulatedDesktop.ps1" -SessionDirectory $session -Checkpoint resumed
}
Send-WorldPulse turn @{RightX=0.65} 450
Send-WorldPulse walk @{LeftY=0.8} 950
if ($MeasureTiming) {
    & "$PSScriptRoot/Measure-SimulatedTiming.ps1" -SessionDirectory $session -Checkpoint walk @timingOptions
}
