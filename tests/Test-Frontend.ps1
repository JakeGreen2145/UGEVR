#requires -Version 7.0
# Run after dotnet build frontend/UGEVR.Frontend -c Release.
param([string]$FrontendPath = "$PSScriptRoot/../frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe")
$ErrorActionPreference = 'Stop'
$frontend = (Resolve-Path -LiteralPath $FrontendPath).Path
$folder = Join-Path ([IO.Path]::GetTempPath()) ("UGEVR frontend " + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
$current = Get-Process -Id $PID
$session = [ordered]@{
    schema_version='1'; run_id=[guid]::NewGuid().ToString(); state='active'; executable=$current.Path
    process_id="$PID"; process_start_utc_ticks="$($current.StartTime.ToUniversalTime().Ticks)"
    owned_process='false'; last_error=''; cleanup_complete='false'
}
$heartbeat = [ordered]@{
    schema_version='1'; run_id=$session.run_id; process_id="$PID"; engine_ready='true'
    runtime='openvr'; runtime_ready='false'; rendering_active='false'; acknowledged_revision='0'; submitted_pairs='0'
}
function Write-Receipt($Name, $Fields) {
    $lines = foreach ($field in $Fields.GetEnumerator()) {
        "$($field.Key): " + (ConvertTo-Json -Compress -InputObject $field.Value)
    }
    Set-Content -LiteralPath "$folder/$Name.yaml" -Value $lines -Encoding utf8NoBOM
}
function Assert-Contains($Output, $Expected) {
    foreach ($item in $Expected) {
        if (!$Output.Contains($item)) { throw "Expected '$item' in $Output" }
    }
}
function Read-SessionView {
    $out = '' | & $frontend session $folder | Out-String
    if ($LASTEXITCODE) { throw $out }
    return $out
}
try {
    $out = '' | & $frontend inspect $frontend | Out-String
    Assert-Contains $out @('Engine        unconfirmed', 'Provider handoff', 'Runtime support and loader compatibility are unverified')
    $out = '' | & $frontend inspect "$folder/missing.exe" | Out-String
    Assert-Contains $out @('Inspection refused', 'read access')
    Write-Receipt session $session
    Assert-Contains (Read-SessionView) @('Injector      missing', 'Engine ready  unknown')
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Process       matched', 'Engine ready  true', 'Runtime ready false', 'Stream        unavailable')
    $heartbeat.runtime_ready='true'
    $heartbeat.rendering_active='true'
    $heartbeat.submitted_pairs='12'
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Runtime ready true', 'Rendering     true', 'Pairs so far  12', 'Headset image unverified')
    $session.executable=$frontend
    Write-Receipt session $session
    Assert-Contains (Read-SessionView) @('executable mismatch', 'Runtime ready unknown', 'Pairs so far  unknown')
    $session.executable=$current.Path
    $session.process_start_utc_ticks='1'
    Write-Receipt session $session
    Assert-Contains (Read-SessionView) @('creation time mismatch', 'Runtime ready unknown')
    $session.process_start_utc_ticks="$($current.StartTime.ToUniversalTime().Ticks)"
    Write-Receipt session $session
    [IO.File]::SetLastWriteTimeUtc("$folder/injector-status.yaml", [datetime]::UtcNow.AddMinutes(-1))
    Assert-Contains (Read-SessionView) @('Injector      stale', 'Runtime ready unknown')
    $heartbeat.process_id='0'
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Injector      identity_mismatch', 'Runtime ready unknown')
    $heartbeat.process_id="$PID"
    $heartbeat.run_id=[guid]::NewGuid().ToString()
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Injector      identity_mismatch', 'Runtime ready unknown')
    $start = [Diagnostics.ProcessStartInfo]::new($frontend)
    $start.ArgumentList.Add('session')
    $start.ArgumentList.Add($folder)
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    $child=[Diagnostics.Process]::Start($start)
    try {
        do {
            $line=$child.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            if ($null -eq $line) { throw 'No refresh prompt' }
        } until ($line.StartsWith('R refreshes'))
        $session.run_id=$heartbeat.run_id
        Write-Receipt session $session
        $child.StandardInput.WriteLine('r')
        $child.StandardInput.Close()
        $text=$child.StandardOutput.ReadToEndAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        Assert-Contains $text @('Session identity changed', 'First refusal')
        if ($text.Contains('Runtime ready true')) { throw 'Accepted a replacement run' }
    } finally {
        if (!$child.HasExited -and !$child.WaitForExit(2000)) { $child.Kill() }
        $child.Dispose()
    }
    if (@(Get-ChildItem -LiteralPath $folder -Force).Count -ne 2) { throw 'Unexpected session writes' }
    'PASS frontend inspection, partial readiness, process identity, heartbeat freshness and run replacement'
} finally {
    foreach ($name in 'session.yaml','injector-status.yaml') {
        $file = Join-Path $folder $name
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    [IO.Directory]::Delete($folder)
}
