# Use the real boot runner and housekeeping guard, with synthetic dependencies.
$ErrorActionPreference = 'Stop'
$fixtureKey = [guid]::NewGuid().ToString('N')
$root = Join-Path ([IO.Path]::GetTempPath()) ('boot-scope-'+$fixtureKey)
$prior = @{}
foreach ($key in 'LOCALAPPDATA','VR_PATHREG_OVERRIDE','UGEVR_SKIP_BITMAP_HOUSEKEEPING','UGEVR_BOOT_CONFINEMENT_PATH','UGEVR_BOOT_CONFINEMENT_SHA256') {
    $prior[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
}
$events = New-Object 'Collections.Generic.List[string]'
function Assert-Scoped([string]$Name) {
    if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -cne '1') { throw "Missing suppression at $Name" }
    $events.Add($Name)
}
function Test-Path($LiteralPath,$PathType) {
    if ($LiteralPath -eq $log) { return $true }
    $events.Add('lookup')
    if ($LiteralPath -eq 'X:\UGEVR\RawStereo') { return [IO.Directory]::Exists($store) }
    if ($LiteralPath -in $config,$stamp) { return [IO.File]::Exists($LiteralPath) }
    throw 'Unexpected fixture path'
}
function Get-Command($Name,$CommandType,$ErrorAction) {
    if ($Name -ne 'python' -or $CommandType -ne 'Application') { throw 'Unexpected fixture lookup' }
    [pscustomobject]@{Source='fixture-housekeeping.exe'}
}
function Start-Process($FilePath,$ArgumentList,$WindowStyle,[switch]$PassThru) {
    $events.Add('launch')
    if ($FilePath -ne 'fixture-housekeeping.exe' -or $ArgumentList[1] -ne '--apply' -or
        $ArgumentList[2] -ne '--automatic') { throw 'Unexpected fixture launch' }
    [IO.File]::WriteAllText($stamp,'fixture sweep')
    $fake = [pscustomobject]@{Id=123}
    $fake | Add-Member ScriptMethod Dispose {}
    $fake
}
function Start-Sleep($Seconds) {}
function Get-Process($Name) {
    if ($Name -ne 'vrserver') { throw 'Unexpected process lookup' }
    [pscustomobject]@{Id=11}
}
function Write-Stub($Name,$Body) { [IO.File]::WriteAllText((Join-Path $root $Name),$Body) }
$store = "$root\store"
$config = "$root\UGEVR\raw-bmp-root.txt"
$stamp = "$root\UGEVR\raw-bmp-prune.json"
try {
    $null = [IO.Directory]::CreateDirectory("$root\UGEVR")
    $null = [IO.Directory]::CreateDirectory($store)
    $env:LOCALAPPDATA = $root
    [IO.File]::WriteAllText($config,'X:\UGEVR\RawStereo')
    [IO.File]::WriteAllText("$store\sentinel.bmp",'unchanged')
    $runner = [IO.File]::ReadAllText("$PSScriptRoot\Invoke-IsolatedBootCheck.ps1")
    if (!$runner.Contains('Local\UGEVR-Smoke')) { throw 'Expected boot mutex' }
    Write-Stub 'Invoke-IsolatedBootCheck.ps1' ($runner.Replace('Local\UGEVR-Smoke','Local\'+$fixtureKey))
    Copy-Item -LiteralPath "$PSScriptRoot\Invoke-BitmapHousekeeping.ps1" -Destination $root
    $env:UGEVR_BOOT_CONFINEMENT_PATH = "$root\binding.json"
    $env:UGEVR_BOOT_CONFINEMENT_SHA256 = 'fixture-binding'
    Write-Stub 'PrivateBootConfinement.ps1' @'
function Read-PrivateBootBinding($Path,$Hash) {
    if ($Path -cne $env:UGEVR_BOOT_CONFINEMENT_PATH -or $Hash -cne 'fixture-binding') {
        throw 'Changed boot confinement binding'
    }
    @{runtime="$root\runtime"}
}
function Get-BootPlatformSources { @{} }
function Assert-PrivateBootInventory($Binding,$Platform,$Repo) { $Binding.runtime }
'@
    Write-Stub 'Use-IsolatedTestHeadset.ps1' @'
param([switch]$SimulateHands,[switch]$StartMonitorWithSlowShutdown,[hashtable]$RefusalBoot,$Runtime,$PrivateBootConfinement)
if (!$PrivateBootConfinement -or $Runtime -cne $PrivateBootConfinement.runtime) { throw 'Missing confinement' }
$env:VR_PATHREG_OVERRIDE = "$root\openvrpaths.vrpath"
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
# Exercise the same guard during simulated teardown even though the current
# pre-client stop does not itself call housekeeping.
& "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1"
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
    $bindingPath = $env:UGEVR_BOOT_CONFINEMENT_PATH
    foreach ($guard in 'binding','inherited') {
        $events.Clear()
        $env:VR_PATHREG_OVERRIDE = $null
        if ($guard -eq 'binding') {
            $env:UGEVR_BOOT_CONFINEMENT_PATH = $null
            $expectedGuard = 'Reviewed private boot confinement inputs are required.'
        } else {
            $env:VR_PATHREG_OVERRIDE = "$root\foreign.vrpath"
            $expectedGuard = 'Inherited runtime overrides are outside the private boot scope.'
        }
        try {
            & "$root\Invoke-IsolatedBootCheck.ps1" | Out-Null
            throw 'Missing pre-monitor guard refusal'
        } catch {
            if ($_.Exception.Message -cne $expectedGuard) { throw }
        }
        if ($events.Count) { throw 'Refused guard started boot or housekeeping' }
        $env:UGEVR_BOOT_CONFINEMENT_PATH = $bindingPath
    }
    foreach ($original in $null,'0','1','prior') {
        foreach ($case in 'startup','audit','stop','complete','success') {
            $events.Clear()
            [Environment]::SetEnvironmentVariable('UGEVR_SKIP_BITMAP_HOUSEKEEPING',$original,'Process')
            $env:VR_PATHREG_OVERRIDE = $null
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
                $env:LOCALAPPDATA -cne $root -or $env:VR_PATHREG_OVERRIDE -cne "$root\openvrpaths.vrpath" -or
                [IO.File]::ReadAllText($config) -cne 'X:\UGEVR\RawStereo' -or
                [IO.File]::ReadAllText("$store\sentinel.bmp") -cne 'unchanged' -or
                [IO.File]::Exists($stamp)) { throw "Isolation or restoration failed at $case" }
        }
    }
    # Prove the opted-in store would sweep without suppression. The launcher
    # above only writes a disposable stamp and cannot start a process.
    $events.Clear()
    $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING = $null
    & "$root\Invoke-BitmapHousekeeping.ps1"
    if (($events -join ' ') -cne 'lookup lookup lookup launch' -or
        [IO.File]::ReadAllText($stamp) -cne 'fixture sweep') { throw 'Missing enabled sweep control' }
    'PASS two pre-monitor refusals and 20 scoped boot cases: no startup/teardown lookup, launch or stamp; opted-in sweep positive control passed'
} finally {
    foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key,$prior[$key],'Process') }
    [AppDomain]::CurrentDomain.SetData($fixtureKey,$null)
    foreach ($file in [IO.Directory]::GetFiles($root)) { [IO.File]::Delete($file) }
    [IO.File]::Delete($stamp)
    [IO.File]::Delete($config)
    [IO.File]::Delete("$store\sentinel.bmp")
    [IO.Directory]::Delete($store)
    [IO.Directory]::Delete("$root\UGEVR")
    [IO.Directory]::Delete($root)
}
foreach ($key in $prior.Keys) {
    if ([Environment]::GetEnvironmentVariable($key,'Process') -cne $prior[$key]) { throw "Leaked fixture environment: $key" }
}
'PASS inherited process environment restored'
