# Called by the isolated headset and tracking scripts. Only the configured
# workstation opts in. Keep the sweep and SteamVR shutdown independent of I/O.
$ErrorActionPreference = 'Stop'
if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -ceq '1') { return }
$profile = Join-Path $env:LOCALAPPDATA 'UGEVR'
$config = Join-Path $profile 'raw-bmp-root.txt'
if (!(Test-Path -LiteralPath $config -PathType Leaf)) { return }
if ([IO.File]::ReadAllText($config).Trim() -ne 'X:\UGEVR\RawStereo') { return }
if (!(Test-Path -LiteralPath 'X:\UGEVR\RawStereo' -PathType Container)) {
    Write-Warning 'X: bitmap store unavailable. Raw captures will not fall back to C:.'
    return
}
$stamp = Join-Path $profile 'raw-bmp-prune.json'
if ((Test-Path -LiteralPath $stamp) -and (Get-Item -LiteralPath $stamp).LastWriteTimeUtc -gt [DateTime]::UtcNow.AddMinutes(-30)) { return }
$script = Join-Path (Split-Path $PSScriptRoot -Parent) 'diagnostics\prune_bitmaps.py'
try {
    $python = (Get-Command python -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $worker = Start-Process -FilePath $python -WindowStyle Hidden -PassThru -ArgumentList @(
        ('"' + $script + '"'), '--apply', '--automatic')
    Write-Verbose "Started raw bitmap housekeeping PID $($worker.Id)"
    $worker.Dispose()
} catch {
    Write-Warning "Could not start bitmap housekeeping. $($_.Exception.Message)"
}
