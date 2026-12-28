# Dot-source in a session test after selecting its private $folder.
# Use the test process as the live player. The caller controls when the
# directory, session receipt and first heartbeat become visible.
$current = Get-Process -Id $PID
$ticks = $current.StartTime.ToUniversalTime().Ticks
$session = [ordered]@{
    schema_version='1'; run_id=[guid]::NewGuid().ToString(); state='active'; executable=$current.Path
    process_id="$PID"; process_start_utc_ticks="$ticks"
    owned_process='true'; last_error=''; cleanup_complete='false'
}
$heartbeat = [ordered]@{
    schema_version='1'; run_id=$session.run_id; process_id="$PID"; engine_ready='true'
    runtime='openvr'; runtime_ready='true'; rendering_active='false'; acknowledged_revision='0'; submitted_pairs='0'
}
function Write-Receipt($Name, $Fields, [scriptblock]$WaitForReader = { Start-Sleep -Milliseconds 20 }) {
    $lines = foreach ($field in $Fields.GetEnumerator()) {
        "$($field.Key): " + (ConvertTo-Json -Compress -InputObject $field.Value)
    }
    Set-Content -LiteralPath "$folder/fixture.tmp" -Value $lines -Encoding utf8NoBOM
    # Windows can report access denied when an open reader disallows replacement.
    for ($attempt = 0; ; $attempt++) {
        try { [IO.File]::Move("$folder/fixture.tmp", "$folder/$Name.yaml", $true); break }
        catch [IO.IOException], [UnauthorizedAccessException] {
            if ($attempt -ge 9) { throw }
            & $WaitForReader
        }
    }
}

function Assert-Contains($Output, $Expected) {
    foreach ($item in $Expected) {
        if (!$Output.Contains($item)) { throw "Expected '$item' in $Output" }
    }
}

function Start-FrontendPrompt([string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($frontend)
    foreach ($item in $Arguments) { $start.ArgumentList.Add($item) }
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    return [Diagnostics.Process]::Start($start)
}
function Read-Prompt($Child, $Prefix) {
    $lines = @()
    do {
        $line=$Child.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($null -eq $line) { throw "Missing prompt '$Prefix' in $lines" }
        $lines += $line
    } until ($line.StartsWith($Prefix))
    return $lines -join "`n"
}
