#requires -Version 7.0
# Only launch the controller's own help command, without a game or a runtime.
param([string]$FrontendPath = "$PSScriptRoot/../frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe")
$ErrorActionPreference = 'Stop'
$frontend = (Resolve-Path -LiteralPath $FrontendPath).Path
$controller = Join-Path (Split-Path $frontend) 'UGEVR.Controller.exe'
$root = [IO.Directory]::CreateTempSubdirectory('UGEVR retry ')
$old = Join-Path $root.FullName 'previous'
$new = Join-Path $root.FullName 'retry'
$launch = @('--exe', $controller, '--prepared', 'true', '--game-arg', 'help', '--timeout-seconds', '5')
$retry = @('retry-launch', '--retry-session-dir', $old, '--session-dir', $new) + $launch
function Assert-Retry([bool]$Ok, [string]$Message) { if (!$Ok) { throw $Message } }
try {
    $first = & $controller launch --session-dir $old @launch | Out-String
    Assert-Retry ($LASTEXITCODE -eq 3) "Expected help to exit before readiness. $first"
    $file = Join-Path $old 'session.yaml'
    $original = [IO.File]::ReadAllText($file)
    $run = [regex]::Match($original,'(?m)^run_id: "([0-9a-f-]{36})"').Groups[1].Value
    Assert-Retry ($run.Length -eq 36) 'Missing initial run.'
    $failed = $original.Replace('state: "stopped"','state: "failed"').Replace('last_error: ""','last_error: "original refusal"')
    [IO.File]::WriteAllText($file, $failed)
    $out = "RETRY $([guid]::NewGuid())" | & $frontend @retry | Out-String
    Assert-Retry ($LASTEXITCODE -eq 2 -and $out.Contains('Cancelled') -and $out.Contains('original refusal') -and !(Test-Path $new)) $out
    # Replace the selected receipt while the prompt is open.
    $start = [Diagnostics.ProcessStartInfo]::new($frontend)
    foreach ($arg in $retry) { $start.ArgumentList.Add($arg) }
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $child = [Diagnostics.Process]::Start($start)
    try {
        do {
            $line = $child.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            Assert-Retry ($null -ne $line) 'Missing retry prompt.'
        } until ($line.StartsWith("Type RETRY $run "))
        [IO.File]::WriteAllText($file, $failed.Replace($run, [guid]::NewGuid().ToString()))
        $child.StandardInput.WriteLine("RETRY $run")
        $child.StandardInput.Close()
        Assert-Retry ($child.WaitForExit(10000)) 'Retry failed to terminate.'
        $out = $child.StandardOutput.ReadToEnd()
        Assert-Retry ($child.ExitCode -eq 2 -and $out.Contains('Session identity changed') -and !(Test-Path $new)) $out
    } finally {
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
        $child.Dispose()
    }
    [IO.File]::WriteAllText($file, $failed.Replace('cleanup_complete: "true"','cleanup_complete: "false"'))
    $out = "RETRY $run" | & $frontend @retry | Out-String
    Assert-Retry ($LASTEXITCODE -eq 2 -and $out.Contains('confirmed cleanup') -and !(Test-Path $new)) $out
    [IO.File]::WriteAllText($file, $failed)
    $out = "RETRY $run" | & $frontend @retry | Out-String
    Assert-Retry ($LASTEXITCODE -eq 3 -and $out.Contains('New launch result') -and $out.Contains('original refusal')) $out
    $receipt = [IO.File]::ReadAllText((Join-Path $new 'session.yaml'))
    Assert-Retry ($receipt.Contains("retry_of_run_id: ""$run""") -and $receipt.Contains('cleanup_complete: "true"')) $receipt
    Assert-Retry ([IO.File]::ReadAllText($file) -ceq $failed) 'Old receipt changed.'
    Assert-Retry ([IO.File]::ReadAllText((Join-Path $new 'process-stdout.log')).Contains('UGEVR launch')) 'Missing help output.'
    'PASS frontend retry cancellation, cleanup guard, prior failure and linked launch'
} finally {
    if ($root.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $root.Name.StartsWith('UGEVR retry ')) {
        Remove-Item -LiteralPath $root.FullName -Recurse -Force
    }
}
