param([Parameter(Mandatory)][string]$Attempt)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\PanelMotion.ps1"
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
$pose = Join-Path $repo 'diagnostics\test-hmd-driver\pose.txt'
$attemptPath = (Resolve-Path -LiteralPath $Attempt).ProviderPath
$journal = Join-Path $attemptPath 'simulator-motion.json'
$lock = New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$owned = $false
try {
    try { $owned = $lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (!$owned -or (Get-Process PanelValidation,vrserver,vrmonitor,vrcompositor -ErrorAction SilentlyContinue)) {
        throw 'Recovery requires the panel player and SteamVR to be stopped.'
    }
    Update-PanelPoseFromJournal $pose $journal -Restore
    [IO.File]::WriteAllText((Join-Path $attemptPath 'simulator-motion-restored.txt'),'original bytes restored')
} finally {
    if ($owned) { $lock.ReleaseMutex() }
    $lock.Dispose()
}
