#requires -Version 7.0
param([ValidateSet('Prepare','Update','Remove')][string]$Interrupt, [string]$Fixture)
$ErrorActionPreference = 'Stop'
$manager = Join-Path $PSScriptRoot 'Manage-Installation.ps1'
$parent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../.local-tools/installation-crash'))
if ($Interrupt) {
    if ((Split-Path $Fixture -Parent) -ne $parent -or (Split-Path $Fixture -Leaf) -notmatch '^[a-f0-9]{32}$') {
        throw 'Expected private crash fixture.'
    }
} else {
    $Fixture = Join-Path $parent ([guid]::NewGuid().ToString('N'))
}
$game = Join-Path $Fixture 'game'
$payload = Join-Path $Fixture 'payload'
$store = Join-Path $Fixture 'receipts'
$options = @{GameExecutable=(Join-Path $game 'Example.exe'); InstallDirectory=$store}
if ($Interrupt) {
    # Interrupt the actual child after a target changed and before its receipt commit.
    if ($Interrupt -in 'Prepare','Update') {
        $source = Join-Path $PSScriptRoot 'Deploy-Session.ps1'
        $pattern = if ($Interrupt -eq 'Prepare') { "receipt.state='deploying'" } else { "restore_state='deployed'" }
        $Interrupt = 'Update'
        $options.DistributionRoot = $payload
    } else {
        $source = Join-Path $PSScriptRoot 'Deployment-Receipt.ps1'
        $pattern = '# A reserved temporary file'
    }
    $line = (Select-String -LiteralPath $source -SimpleMatch $pattern).LineNumber
    if ($Interrupt -eq 'Remove') { $line++ }
    $null = Set-PSBreakpoint -Script $source -Line $line -Action { [Environment]::Exit(91) }
    & $manager @options -Operation $Interrupt
    throw 'Crash breakpoint was not reached.'
}
function Assert([bool]$Condition,[string]$Message) { if (!$Condition) { throw $Message } }
function Invoke-Interruption([string]$Action) {
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    if ([IO.Path]::GetFileNameWithoutExtension($info.FileName) -eq 'dotnet') {
        $info.ArgumentList.Add((Join-Path $PSHOME 'pwsh.dll'))
    }
    foreach ($value in '-NoProfile','-File',$PSCommandPath,'-Interrupt',$Action,'-Fixture',$Fixture) {
        $info.ArgumentList.Add($value)
    }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $child = [Diagnostics.Process]::Start($info)
    try {
        if (!$child.WaitForExit(30000)) { $child.Kill(); $child.WaitForExit(); throw 'Crash fixture timeout.' }
        Assert ($child.ExitCode -eq 91) "Missing $Action interruption (exit $($child.ExitCode))."
    } finally { $child.Dispose() }
}
function Check-Files([string]$A,[string]$B) {
    Assert ([IO.File]::ReadAllText("$game/a") -eq $A) 'Wrong first file.'
    Assert ([IO.File]::ReadAllText("$game/b") -eq $B) 'Wrong second file.'
    Assert ([IO.File]::ReadAllText("$game/save") -eq 'unchanged') 'Save changed.'
}
$null = New-Item -ItemType Directory -Path $game,$payload -Force
try {
    [IO.File]::WriteAllText($options.GameExecutable,'synthetic')
    [IO.File]::WriteAllText("$game/save",'unchanged')
    foreach ($name in 'a','b') {
        [IO.File]::WriteAllText("$game/$name",'original')
        [IO.File]::WriteAllText("$payload/$name",'one')
    }
    $installed = & $manager @options -Operation Install -DistributionRoot $payload -ReplaceRelativePath a,b
    $first = Join-Path $store "generations/$($installed.generations[0])"
    $refused = $false
    try { & "$PSScriptRoot/Deploy-Session.ps1" -Operation Restore -GameRoot $game -SessionDirectory $first }
    catch { $refused = $_.Exception.Message -like '*persistent receipts*' }
    Assert $refused 'Transient restore accepted a persistent generation.'
    foreach ($name in 'a','b') { [IO.File]::WriteAllText("$payload/$name",'two') }
    Invoke-Interruption Prepare
    Check-Files one one
    Assert ((& $manager @options -Operation Status).state -eq 'preparing') 'Missing pre-mutation state.'
    $untouched = & $manager @options -Operation Recover
    Assert ($untouched.state -eq 'active' -and $untouched.generation_count -eq 1) 'Preparation lost previous generation.'
    Check-Files one one
    Invoke-Interruption Update
    Check-Files two one
    Assert ((& $manager @options -Operation Status).state -eq 'deploying') 'Missing interrupted update.'
    $journal = Join-Path $store 'installation.yaml'
    $before = [IO.File]::ReadAllText($journal)
    $generation = ($before | ConvertFrom-Json).generations[-1]
    $receipt = Join-Path $store "generations/$generation/deployment-receipt.yaml"
    [IO.File]::Move($receipt, "$receipt.hidden")
    $refused = $false
    try { & $manager @options -Operation Recover }
    catch { $refused = $_.Exception.Message -like '*Missing installation generation receipt*' }
    Assert ($refused -and [IO.File]::ReadAllText($journal) -ceq $before) 'Recovery forgot deployed files.'
    Check-Files two one
    [IO.File]::Move("$receipt.hidden", $receipt)
    $recovered = & $manager @options -Operation Recover
    Assert ($recovered.state -eq 'active' -and $recovered.generation_count -eq 1) 'Lost previous generation.'
    Check-Files one one
    $null = & $manager @options -Operation Update -DistributionRoot $payload
    Invoke-Interruption Remove
    Check-Files one two
    Assert ((& $manager @options -Operation Status).state -eq 'removing') 'Missing interrupted removal.'
    [IO.File]::WriteAllText("$game/b",'external')
    $refused = $false
    try { & $manager @options -Operation Recover } catch { $refused = $_.Exception.Message -like '*preserved changed files*' }
    Assert $refused 'Recovery ignored changed bytes.'
    Check-Files one external
    [IO.File]::WriteAllText("$game/b",'two')
    Assert ((& $manager @options -Operation Recover).state -eq 'removed') 'Removal recovery failed.'
    Check-Files original original
    'PASS interrupted update and removal, conflict retry, original bytes, persistent receipt isolation'
} finally {
    $resolved = (Resolve-Path -LiteralPath $Fixture).ProviderPath
    if ((Split-Path $resolved -Parent) -ne $parent -or (Split-Path $resolved -Leaf) -notmatch '^[a-f0-9]{32}$') {
        throw 'Unexpected crash fixture cleanup path.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
