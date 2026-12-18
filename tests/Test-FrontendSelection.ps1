#requires -Version 7.0
param([string]$FrontendPath = "$PSScriptRoot/../frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe")
$ErrorActionPreference = 'Stop'
$frontend = (Resolve-Path -LiteralPath $FrontendPath).Path
$folder = Join-Path ([IO.Path]::GetTempPath()) ("UGEVR selection " + [guid]::NewGuid().ToString('N'))
$previousHome = $env:UGEVR_FRONTEND_HOME
$current = Get-Process -Id $PID
$session = [ordered]@{
    schema_version='1'; run_id=[guid]::NewGuid().ToString(); state='active'; executable=$current.Path
    process_id="$PID"; process_start_utc_ticks="$($current.StartTime.ToUniversalTime().Ticks)"
    owned_process='true'; last_error=''; cleanup_complete='false'
}
$heartbeat = [ordered]@{
    schema_version='1'; run_id=$session.run_id; process_id="$PID"; engine_ready='true'
    runtime='openvr'; runtime_ready='true'; rendering_active='false'; acknowledged_revision='0'; submitted_pairs='0'
}
$selection=@('wait-session','--session-dir',$folder,'--exe',$current.Path)
$identity=@('--expected-run-id',$session.run_id,'--process-id',"$PID",'--process-start-utc-ticks',$session.process_start_utc_ticks)
function Write-Receipt($Name, $Fields) {
    $lines = foreach ($field in $Fields.GetEnumerator()) {
        "$($field.Key): " + (ConvertTo-Json -Compress -InputObject $field.Value)
    }
    Set-Content -LiteralPath "$folder/fixture.tmp" -Value $lines -Encoding utf8NoBOM
    [IO.File]::Move("$folder/fixture.tmp", "$folder/$Name.yaml", $true)
}
function Assert-Contains($Output, $Expected) {
    foreach ($item in $Expected) {
        if (!$Output.Contains($item)) { throw "Expected '$item' in $Output" }
    }
}
function Test-Selection($Arguments, $Code, $Expected) {
    $out = '' | & $frontend @Arguments | Out-String
    if ($LASTEXITCODE -ne $Code) { throw "Expected exit $Code, got $LASTEXITCODE in $out" }
    Assert-Contains $out $Expected
    if ($Code -and $out.Contains('Selected game session.')) { throw "False selection in $out" }
}
function Read-Until($Child, $Prefix) {
    $lines = @()
    do {
        $line=$Child.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($null -eq $line) { throw "Missing prompt '$Prefix' in $lines" }
        $lines += $line
    } until ($line.StartsWith($Prefix))
    return $lines -join "`n"
}
try {
    $env:UGEVR_FRONTEND_HOME=Join-Path $folder 'isolated-preferences'
    Test-Selection ($selection + @('--process-id',"$PID")) 2 @('creation time together')
    Test-Selection ($selection + @('--timeout-seconds','301')) 2 @('1 through 300')
    Test-Selection ($selection + @('--timeout-seconds','0')) 2 @('1 through 300')
    Test-Selection ($selection + @('--timeout-seconds','1')) 4 @('Session selection timed out.', 'waiting_for_session')
    if (Test-Path -LiteralPath $folder) { throw 'Waiting created the target directory' }

    $start = [Diagnostics.ProcessStartInfo]::new($frontend)
    foreach ($item in ($selection + $identity + @('--timeout-seconds','10'))) { $start.ArgumentList.Add($item) }
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    $child=[Diagnostics.Process]::Start($start)
    try {
        $null=Read-Until $child 'Waiting up to 10 seconds'
        $null=New-Item -ItemType Directory -Path $folder
        Write-Receipt session $session
        Write-Receipt injector-status $heartbeat
        $view=Read-Until $child 'R refreshes'
        Assert-Contains $view @('Selected game session.',$session.run_id,'Runtime ready true','Rendering     false',
            'Pairs so far  0','Stream        unavailable','Headset image unverified')
        $session.run_id=[guid]::NewGuid().ToString()
        $heartbeat.run_id=$session.run_id
        Write-Receipt session $session
        Write-Receipt injector-status $heartbeat
        $child.StandardInput.WriteLine('R')
        $child.StandardInput.Close()
        $rest=$child.StandardOutput.ReadToEndAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        Assert-Contains $rest @('Session identity changed')
        if ($rest.Contains($session.run_id) -or !$child.WaitForExit(2000) -or $child.ExitCode -ne 2) {
            throw "Refresh accepted replacement run in $rest"
        }
    } finally {
        if (!$child.HasExited) { $child.Kill() }
        $child.Dispose()
    }
    Test-Selection ($selection + $identity) 3 @('Session selection refused.', 'run_mismatch')
    Test-Selection ($selection + @('--process-id',"$PID",'--process-start-utc-ticks','1')) 3 @('Session selection refused.', 'process_mismatch')
    Test-Selection @('wait-session','--session-dir',$folder,'--exe',$frontend) 3 @('Session selection refused.', 'executable_mismatch')
    $heartbeat.runtime_ready='false'
    Write-Receipt injector-status $heartbeat
    Test-Selection ($selection + @('--timeout-seconds','1')) 4 @('Session selection timed out.', 'waiting_for_runtime')
    $heartbeat.runtime_ready='true'
    Write-Receipt injector-status $heartbeat
    Test-Selection ($selection + @('--timeout-seconds','300')) 0 @('Waiting up to 300 seconds', 'Selected game session.')
    $render=$selection + @('--wait-for-render','true','--timeout-seconds','1')
    Test-Selection $render 4 @('Session selection timed out.', 'waiting_for_render')
    $heartbeat.rendering_active='true'
    $heartbeat.submitted_pairs='1'
    Write-Receipt injector-status $heartbeat
    Test-Selection $render 0 @('Selected game session.', 'Pairs so far  1')
    $session.state='failed'
    Write-Receipt session $session
    Test-Selection $selection 3 @('Session selection refused.', 'session_failed')
    if (@(Get-ChildItem -LiteralPath $folder -Force).Count -ne 2) { throw 'Unexpected files written by wait-session' }
    'PASS selection wait, identity constraints, readiness, terminal refusal and pinned refresh'
} finally {
    $env:UGEVR_FRONTEND_HOME=$previousHome
    foreach ($name in 'session.yaml','injector-status.yaml','fixture.tmp') {
        $file=Join-Path $folder $name
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    if (Test-Path -LiteralPath $folder) { [IO.Directory]::Delete($folder) }
}
