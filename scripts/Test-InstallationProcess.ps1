#requires -Version 7.0
# Use two disposable copies of the console as same-name process fixtures.
param([string]$FrontendPath = "$PSScriptRoot/../frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe")
$ErrorActionPreference = 'Stop'
$source = Split-Path (Resolve-Path -LiteralPath $FrontendPath).ProviderPath -Parent
$manager = Join-Path $PSScriptRoot 'Manage-Installation.ps1'
$parent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.local-tools/installation-process'))
$fixture = Join-Path $parent ([guid]::NewGuid().ToString('N'))
$selected = Join-Path $fixture 'selected'
$other = Join-Path $fixture 'other'
$payload = Join-Path $fixture 'payload'
$null = New-Item -ItemType Directory -Force -Path $selected,$other,$payload
$target = @{GameExecutable="$selected/UGEVR.Frontend.exe"; InstallDirectory="$fixture/installation"}
function Start-ConsoleFixture([string]$Directory) {
    $info = [Diagnostics.ProcessStartInfo]::new("$Directory/UGEVR.Frontend.exe")
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.Environment['UGEVR_FRONTEND_HOME']="$fixture/preferences"
    $info.ArgumentList.Add('session')
    $info.ArgumentList.Add("$fixture/absent-session")
    return [Diagnostics.Process]::Start($info)
}
function Close-ConsoleFixture($Child) {
    if ($Child) {
        if (!$Child.HasExited) {
            $Child.StandardInput.Close()
            if (!$Child.WaitForExit(5000)) { $Child.Kill(); $Child.WaitForExit() }
        }
        $Child.Dispose()
    }
}
function Assert-RunningRefusal([string]$Operation) {
    $extra = @{}
    if ($Operation -eq 'Install') { $extra.DistributionRoot = $payload }
    try { $null = & $manager @target @extra -Operation $Operation }
    catch {
        if ($_.Exception.Message -like '*Close the selected game*') { return }
        throw
    }
    throw "Accepted $Operation while selected image was live."
}
$one = $two = $null
try {
    foreach ($directory in $selected,$other) {
        foreach ($file in Get-ChildItem -LiteralPath $source -File -Filter 'UGEVR.*') {
            if ($file.Extension -in '.exe','.dll','.json') {
                Copy-Item -LiteralPath $file.FullName -Destination $directory
            }
        }
    }
    [IO.File]::WriteAllText("$payload/plugin.fixture",'selected')
    $two = Start-ConsoleFixture $other
    $one = Start-ConsoleFixture $selected
    Assert-RunningRefusal Install
    if ((Test-Path "$selected/plugin.fixture") -or $one.HasExited -or $two.HasExited) { throw 'Unexpected fixture change.' }
    Close-ConsoleFixture $one
    $one=$null
    $null = & $manager @target -Operation Install -DistributionRoot $payload
    $one = Start-ConsoleFixture $selected
    Assert-RunningRefusal Remove
    if (!(Test-Path "$selected/plugin.fixture") -or $one.HasExited -or $two.HasExited) { throw 'Live removal touched a fixture.' }
    Close-ConsoleFixture $one
    $one=$null
    $null = & $manager @target -Operation Remove
    if ($two.HasExited -or (Test-Path "$other/plugin.fixture") -or (Test-Path "$selected/plugin.fixture")) {
        throw 'Same-name process isolation failed.'
    }
    'PASS running target blocks install and removal, unrelated same-name process survives'
} finally {
    Close-ConsoleFixture $one
    Close-ConsoleFixture $two
    $resolved = (Resolve-Path -LiteralPath $fixture).ProviderPath
    if ((Split-Path $resolved -Parent) -ne $parent -or (Split-Path $resolved -Leaf) -notmatch '^[a-f0-9]{32}$') {
        throw 'Unexpected process fixture cleanup path.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
