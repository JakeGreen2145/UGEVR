# Use the real boot runner and housekeeping guard, with synthetic dependencies.
$ErrorActionPreference = 'Stop'
$fixtureKey = [guid]::NewGuid().ToString('N')
$root = Join-Path ([IO.Path]::GetTempPath()) ('boot-scope-'+$fixtureKey)
$prior = @{}
foreach ($key in 'LOCALAPPDATA','VR_PATHREG_OVERRIDE','UGEVR_SKIP_BITMAP_HOUSEKEEPING') {
    $prior[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
}
$events = New-Object 'Collections.Generic.List[string]'
function Assert-Scoped([string]$Name) {
    if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -cne '1') { throw "Missing suppression at $Name" }
    $events.Add($Name)
}
function Test-Path($LiteralPath,$PathType) {
    if ($LiteralPath -eq $log) { return $true }
    $events.Add('unexpected-path')
    throw 'Housekeeping reached workstation path checks'
}
function Start-Process { $events.Add('unexpected-launch'); throw 'Unexpected process launch' }
function Start-Sleep($Seconds) {}
function Get-Process($Name) {
    if ($Name -ne 'vrserver') { throw 'Unexpected process lookup' }
    [pscustomobject]@{Id=11}
}
function Write-Stub($Name,$Body) { [IO.File]::WriteAllText((Join-Path $root $Name),$Body) }
try {
    $null = [IO.Directory]::CreateDirectory("$root\UGEVR")
    $env:LOCALAPPDATA = $root
    [IO.File]::WriteAllText("$root\UGEVR\raw-bmp-root.txt",'X:\UGEVR\RawStereo')
    $runner = [IO.File]::ReadAllText("$PSScriptRoot\Invoke-IsolatedBootCheck.ps1")
    if (!$runner.Contains('Local\UGEVR-Smoke')) { throw 'Expected boot mutex' }
    Write-Stub 'Invoke-IsolatedBootCheck.ps1' ($runner.Replace('Local\UGEVR-Smoke','Local\'+$fixtureKey))
    Copy-Item -LiteralPath "$PSScriptRoot\Invoke-BitmapHousekeeping.ps1" -Destination $root
    Write-Stub 'Use-IsolatedTestHeadset.ps1' @'
param([switch]$SimulateHands,[switch]$StartMonitorWithSlowShutdown,[hashtable]$RefusalBoot)
Assert-Scoped 'start'
& "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1"
if ($case -eq 'startup') { throw 'fixture-startup' }
$RefusalBoot.Key = $fixtureKey
[AppDomain]::CurrentDomain.SetData($fixtureKey,@{Log=$log; Policy=@{}})
'started'
'@
    Write-Stub 'RefusedHeadset.ps1' @'
function Get-BootPolicy { @{} }
function Assert-PanelConfigContinuity {}
function Invoke-PanelDriverAudit {
    Assert-Scoped 'audit'
    if ($case -eq 'audit') { throw 'fixture-audit' }
    @{serverPid=11}
}
'@
    Write-Stub 'Stop-RefusedTestHeadset.ps1' @'
param([hashtable]$Boot)
Assert-Scoped 'stop'
if ($Boot.Key -ne $fixtureKey) { throw 'Changed boot token' }
if ($case -eq 'stop') { throw 'fixture-stop' }
@{ServerPid=11;ServerLog=$log;FinalSha256='fixture'}
'@
    Write-Stub 'Assert-SteamVRDriverInventory.ps1' @'
Assert-Scoped 'complete'
if ($case -eq 'complete') { throw 'fixture-complete' }
@{gracefulExit=$true}
'@
    $log = "$root\fixture.log"
    [IO.File]::WriteAllText($log,'Active HMD set to fixture' + [Environment]::NewLine + 'vrcompositor.exe (VRApplication_Background)')
    foreach ($original in $null,'0','1','prior') {
        foreach ($case in 'startup','audit','stop','complete','success') {
            $events.Clear()
            [Environment]::SetEnvironmentVariable('UGEVR_SKIP_BITMAP_HOUSEKEEPING',$original,'Process')
            $env:VR_PATHREG_OVERRIDE = "$root\openvrpaths.vrpath"
            try {
                & "$root\Invoke-IsolatedBootCheck.ps1" | Out-Null
                if ($case -ne 'success') { throw 'Fixture refusal missing' }
            } catch {
                if ($case -eq 'success' -or $_.Exception.Message -cne "fixture-$case") { throw }
            }
            $expected = switch ($case) {
                startup { 'start' }
                audit { 'start audit stop' }
                stop { 'start audit stop' }
                default { 'start audit stop complete' }
            }
            if (($events -join ' ') -cne $expected -or
                $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -cne $original -or
                [IO.File]::Exists("$root\UGEVR\raw-bmp-prune.json")) { throw "Isolation or restoration failed at $case" }
        }
    }
    'PASS scoped boot suppression and restoration across 20 synthetic startup, audit, stop, completion and success paths'
} finally {
    foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key,$prior[$key],'Process') }
    [AppDomain]::CurrentDomain.SetData($fixtureKey,$null)
    foreach ($file in [IO.Directory]::GetFiles($root)) { [IO.File]::Delete($file) }
    [IO.File]::Delete("$root\UGEVR\raw-bmp-root.txt")
    [IO.Directory]::Delete("$root\UGEVR")
    [IO.Directory]::Delete($root)
}
