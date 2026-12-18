param([Parameter(Mandatory=$true)][string]$GameRoot,[string]$OutputName='firewatch-6dof',[string]$SessionDirectory,[switch]$RequireStereoDumps,[switch]$BesideSession)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (Test-Path -LiteralPath "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1") { & "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1" }
$gameEvidence = Join-Path $(if ($SessionDirectory) { $SessionDirectory } else { $GameRoot }) 'UnityVR-evidence'
if (-not (Test-Path -LiteralPath $gameEvidence -PathType Container)) { throw 'Enable Diagnostics.CaptureImages in the plugin and pass -SessionDirectory when using the controller.' }
$bitmapPointer = Join-Path $gameEvidence 'raw-bmp-directory.txt'
$bitmapRoot = if (Test-Path -LiteralPath $bitmapPointer) { [IO.File]::ReadAllText($bitmapPointer).Trim() } else { $gameEvidence }
$outputRoot = Join-Path $repo 'evidence'
if ($BesideSession) {
    if (!$SessionDirectory) { throw 'BesideSession requires a controller session.' }
    $session = Get-Item -LiteralPath $SessionDirectory
    if ($OutputName -notmatch ('^' + [regex]::Escape($session.Name) + '-[a-z0-9_-]+$')) {
        throw 'Expected the session name followed by a sweep suffix.'
    }
    $outputRoot = $session.Parent.FullName
}
$posePath = Join-Path $repo 'diagnostics\test-hmd-driver\pose.txt'
$probePath = Join-Path $repo 'diagnostics\VRProbe\bin\Release\net10.0\VRProbe.exe'
$cases = [ordered]@{x='0.25 1.7 0 0 0 0';y='0 1.9 0 0 0 0';z='0 1.7 0.25 0 0 0';yaw='0 1.7 0 30 0 0';pitch='0 1.7 0 0 20 0';roll='0 1.7 0 0 0 15';reset='0 1.7 0 0 0 0'}
# CameraRestorationPoseDiagnostics reserves eight slots per controller session.
# Existing records prove slots were spent even if earlier images were moved.
if ($SessionDirectory) {
    $used = @(Get-ChildItem -LiteralPath $gameEvidence -File -Filter 'camera-restoration-pose-*.yaml' |
        Where-Object { $_.Name -match '^camera-restoration-pose-[1-8]\.yaml$' }).Count
    if ($used + $cases.Count -gt 8) {
        throw "This session already has $used of 8 camera pose records. Start a fresh session for all $($cases.Count) tracking cases."
    }
}
function Set-DiagnosticPose([byte[]]$Bytes) {
    $writeDeadline = (Get-Date).AddSeconds(5)
    while ($true) {
        try { [IO.File]::WriteAllBytes($posePath, $Bytes); return }
        catch [IO.IOException] { if ((Get-Date) -ge $writeDeadline) { throw }; Start-Sleep -Milliseconds 50 }
    }
}
$initialPose = [IO.File]::ReadAllBytes($posePath)
if ($BesideSession) {
    New-Item -ItemType Directory -Path (Join-Path $outputRoot $OutputName) | Out-Null
}
try {
    foreach ($case in $cases.GetEnumerator()) {
        $outDir = Join-Path $outputRoot "$OutputName\$($case.Key)"
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
        $before = @(Get-ChildItem -LiteralPath $gameEvidence -Filter 'capture-*.json' | Select-Object -ExpandProperty Name)
        Set-DiagnosticPose ([Text.Encoding]::ASCII.GetBytes($case.Value))
        Start-Sleep -Milliseconds 400
        $runtimeJson = & $probePath
        if ($LASTEXITCODE -ne 0) { throw "OpenVR probe failed for $($case.Key)" }
        $runtimeJson | Set-Content -LiteralPath (Join-Path $outDir 'runtime.json') -Encoding utf8
        $runtime = $runtimeJson | ConvertFrom-Json
        if ($runtime.serial -ne 'unityvr-diagnostic-simulated-hmd-001' -or -not $runtime.valid) { throw 'Expected simulated runtime HMD with valid tracking' }
        if ($SessionDirectory) {
            # The producer may be replacing the status file during a probe.
            $statusPath = Join-Path $SessionDirectory 'injector-status.yaml'
            for ($attempt = 0; $attempt -lt 5; $attempt++) {
                try { $status = [IO.File]::ReadAllText($statusPath); break }
                catch [IO.IOException] {
                    if ($attempt -eq 4) { throw }
                    Start-Sleep -Milliseconds 40
                }
            }
            if ($status -notmatch '(?m)^process_id: ([1-9][0-9]*)\s*$' -or
                $runtime.focusProcess -ne [int]$Matches[1] -or $runtime.lastRenderer -ne [int]$Matches[1]) {
                throw "SteamVR focus and renderer must match the session game for $($case.Key)"
            }
        }
        New-Item -ItemType File -Force -Path (Join-Path $gameEvidence 'capture-request') | Out-Null
        $deadline = (Get-Date).AddSeconds(15)
        do {
            Start-Sleep -Milliseconds 100
            $capture = Get-ChildItem -LiteralPath $gameEvidence -Filter 'capture-*.json' | Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $_.Name -notin $before } | Select-Object -First 1
        } while (-not $capture -and (Get-Date) -lt $deadline)
        if (-not $capture) { throw "Timed out capturing $($case.Key)" }
        $record = Get-Content -LiteralPath $capture.FullName -Raw | ConvertFrom-Json
        if ($RequireStereoDumps) {
            # Event 2 closes the right mirror last, after both submission dumps.
            $mirror = Join-Path $bitmapRoot "compositor-right-$($record.frame).bmp"
            $deadline = (Get-Date).AddSeconds(15)
            while ($true) {
                try {
                    $stream = [IO.File]::Open($mirror, 'Open', 'Read', 'None')
                    try { if ($stream.Length -gt 54) { break } }
                    finally { $stream.Dispose() }
                } catch [IO.IOException] { } # Missing or still being written.
                if ((Get-Date) -ge $deadline) { throw "Timed out waiting for $mirror" }
                Start-Sleep -Milliseconds 50
            }
        } else { Start-Sleep -Milliseconds 500 }
        if ($bitmapRoot -ne $gameEvidence) { Copy-Item -LiteralPath $bitmapPointer -Destination $outDir -Force }
        Get-ChildItem -LiteralPath $gameEvidence -Filter "*-$($record.frame).*" |
            Where-Object { $_.Extension -ne '.bmp' } | Copy-Item -Destination $outDir -Force
        if ($bitmapRoot -eq $gameEvidence) {
            # Legacy captures stay in place, even if the sweep is on another drive.
            [IO.File]::WriteAllText((Join-Path $outDir 'raw-bmp-directory.txt'),[IO.Path]::GetFullPath($gameEvidence))
        }
        $record.frame | Set-Content -LiteralPath (Join-Path $outDir 'current-frame.txt') -Encoding ascii
        Write-Output "Captured $($case.Key) at frame $($record.frame), head=$($record.headPosition), restored=$($record.gameCameraRestored)"
    }
} finally {
    Set-DiagnosticPose $initialPose
}
