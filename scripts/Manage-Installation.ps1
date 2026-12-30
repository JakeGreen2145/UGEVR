#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Install','Update','Rollback','Remove','Status','Recover')][string]$Operation,
    [Parameter(Mandatory)][string]$GameExecutable,
    [Parameter(Mandatory)][string]$InstallDirectory,
    [string]$DistributionRoot,
    [string[]]$ReplaceRelativePath = @()
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Deployment-Receipt.ps1')
$deploy = Join-Path $PSScriptRoot 'Deploy-Session.ps1'
$exe = [IO.Path]::GetFullPath($GameExecutable)
$game = Split-Path $exe -Parent
$store = FullDirectory $InstallDirectory
$journal = Join-Path $store 'installation.yaml'
function Assert-Separate([string]$A, [string]$B) {
    if ($A -eq $B -or (IsInside $A $B) -or (IsInside $B $A)) { throw 'Installation, game and payload must have separate roots.' }
}
function Assert-DirectoryPath([string]$Path) {
    if ($Path -eq [IO.Path]::GetPathRoot($Path).TrimEnd([IO.Path]::DirectorySeparatorChar)) { throw 'A drive root is not a valid directory here.' }
    $item = [IO.DirectoryInfo]::new($Path)
    while ($item) {
        if ($item.LinkTarget -or ($item.Exists -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw "Linked directory refused: $($item.FullName)"
        }
        $item = $item.Parent
    }
}
function Assert-Offline {
    foreach ($process in Get-Process -Name ([WildcardPattern]::Escape([IO.Path]::GetFileNameWithoutExtension($exe))) -ErrorAction SilentlyContinue) {
        if (!$process.Path -or $process.Path -eq $exe) { throw 'Close the selected game before changing its installation.' }
    }
}
function Assert-PlayerAdapter {
    # Resolve the inspector from the trusted tool tree, never from game or payload files.
    $controller = Join-Path $PSScriptRoot '../controller/UGEVR.Controller.dll'
    if (!(Test-Path -LiteralPath $controller -PathType Leaf)) {
        $controller = Join-Path $PSScriptRoot '../controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll'
    }
    if (!(Test-Path -LiteralPath $controller -PathType Leaf)) {
        throw 'Missing adapter inspector. Restore the distribution controller or build the Release controller.'
    }
    $output = & dotnet $controller inspect --game-exe $exe --format json
    $exitCode = $LASTEXITCODE
    $report = ($output -join "`n") | ConvertFrom-Json
    $adapter = $report.engine_adapter
    if ($exitCode -ne 0 -or $report.schema_version -ne 1 -or $report.command -cne 'inspect' -or
        $report.state -cne 'completed' -or $report.selected_executable.sha256 -cne $record.executable_sha256 -or
        $adapter.route -cne 'mono_candidate' -or $adapter.inputs_sha256 -cnotmatch '^[0-9a-f]{64}$') {
        throw "Adapter preflight refused ($($adapter.route)). $($adapter.next_step) Inspect the selected player before installing."
    }
    if ($report.runtime_selection.injector -eq 'UnityVRInjector.V5.dll' -or
        (Test-Path -LiteralPath (Join-Path $payload 'BepInEx/plugins/UnityVRInjector/UnityVRInjector.V5.dll'))) {
        throw 'Injector variants require transient deployment so the controller can verify and select one compatible injector.'
    }
}
function Save-Installation {
    # JSON flow mappings are a YAML 1.2 subset. Replace the whole journal atomically.
    AtomicText $journal ((ConvertTo-Json -InputObject $record -Compress -Depth 6) + "`n")
}
function Get-Generation([string]$Id) {
    if ($Id -cnotmatch '^[0-9a-f]{32}$') { throw 'Invalid generation ID.' }
    return CheckedPath $store ("generations/" + $Id)
}
function Get-GenerationReceipt([string]$Id) {
    $directory = Get-Generation $Id
    $receipt = ReadReceipt (CheckedPath $directory 'deployment-receipt.yaml')
    if ($receipt.game_root -ne $game -or $receipt.installation_generation -cne $Id -or !$receipt.files.Count) {
        throw 'Wrong game, installation generation or empty receipt.'
    }
    return $receipt
}
function Get-InstallationStatus {
    $changes = @()
    if ($record.state -eq 'active') {
        $top = Get-GenerationReceipt $record.generations[-1]
        if ($top.state -ne 'active') { throw 'Inconsistent active installation receipt.' }
        foreach ($entry in $top.files) {
            if ((FileHash (CheckedPath $game $entry.relative_path)) -ne $entry.deployed_sha256) { $changes += $entry.relative_path }
        }
    }
    [pscustomobject]@{state=$record.state; generation_count=$record.generations.Count; executable=$exe
        receipt=$journal; generations=@($record.generations); changed_files=$changes}
}
function Undo-Generation {
    $id = $record.generations[-1]
    $dir = Get-Generation $id
    $path = CheckedPath $dir 'deployment-receipt.yaml'
    if (Test-Path -LiteralPath $path) {
        $receipt = Get-GenerationReceipt $id
        if ($receipt.state -ne 'restored') {
            Assert-Offline
            RestoreReceipt $receipt $path $game $dir
        }
    } elseif ($record.state -ne 'preparing') {
        throw 'Missing installation generation receipt. No changes made.'
    }
    $record.generations = @($record.generations | Select-Object -SkipLast 1)
    if (!$record.generations.Count) { $record.state = 'removed' }
    elseif ($record.state -ne 'removing') { $record.state = 'active' }
    Save-Installation
}

Assert-Separate $store $game
Assert-DirectoryPath $game
Assert-DirectoryPath $store
$null = CheckedPath $game ([IO.Path]::GetFileName($exe))
if ([IO.Path]::GetExtension($exe) -ne '.exe' -or !(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Select an existing game executable.' }
$adding = $Operation -in 'Install','Update'
if ($adding) {
    if (!$DistributionRoot) { throw 'Select the distribution payload directory.' }
    $payload = FullDirectory $DistributionRoot
    Assert-DirectoryPath $payload
    Assert-Separate $payload $game
    Assert-Separate $payload $store
} elseif ($DistributionRoot -or $ReplaceRelativePath.Count) { throw 'Only install and update accept payload or replacement options.' }
$null = CheckedPath $store 'installation.yaml'
$null = CheckedPath $store 'installation.lock'
if ($Operation -ne 'Status') { Assert-Offline }
if (!(Test-Path -LiteralPath $journal) -and $Operation -ne 'Install') {
    if ($Operation -eq 'Status') { [pscustomobject]@{state='absent';generation_count=0}; return }
    throw 'No persistent installation receipt.'
}
$null = [IO.Directory]::CreateDirectory($store)
$lock = [IO.File]::Open((Join-Path $store 'installation.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    if (Test-Path -LiteralPath $journal) {
        if ((Get-Item -LiteralPath $journal).Length -gt 1MB) { throw 'Oversize installation journal.' }
        $record = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($journal)) -AsHashtable
        if ($record.schema_version -ne 1 -or $record.executable -ne $exe -or
            $record.executable_sha256 -ne (FileHash $exe) -or $record.generations -isnot [array] -or
            $record.state -notin 'active','preparing','deploying','removing','rolling_back','removed' -or
            (($record.state -eq 'removed') -ne ($record.generations.Count -eq 0))) {
            throw 'Installation identity or journal invalid. Recheck the selected executable and build.'
        }
        $seen = [Collections.Generic.HashSet[string]]::new()
        foreach ($id in $record.generations) {
            $null = Get-Generation $id
            if (!$seen.Add($id)) { throw 'Repeated installation generation.' }
        }
    } else {
        $record = @{schema_version=1; executable=$exe; executable_sha256=(FileHash $exe); state='removed'; generations=@()}
    }
    if ($Operation -eq 'Status') { Get-InstallationStatus; return }
    if ($Operation -eq 'Recover') {
        if ($record.state -in 'preparing','deploying','rolling_back') { Undo-Generation }
        while ($record.state -eq 'removing') { Undo-Generation }
        Get-InstallationStatus
        return
    }
    if ($record.state -notin 'active','removed') { throw 'Interrupted operation. Run Recover before continuing.' }
    if (($Operation -eq 'Install') -ne ($record.state -eq 'removed')) { throw 'Use Install for a new installation or Update for an active one.' }
    $status = Get-InstallationStatus
    if ($status.changed_files.Count) { throw ('Preserved externally changed files: ' + ($status.changed_files -join ', ')) }
    # Validate the entire rollback chain before touching the first target.
    $owned = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($id in $record.generations) {
        $earlier = Get-GenerationReceipt $id
        if ($earlier.state -ne 'active') { throw 'Installation generation is not active.' }
        foreach ($file in $earlier.files) {
            if ($file.owned) {
                $null = $owned.Add($file.relative_path)
                if ($null -ne $file.original_sha256 -and
                    (FileHash (CheckedPath (Get-Generation $id) $file.backup_path)) -ne $file.original_sha256) {
                    throw "Missing or changed installation backup: $($file.relative_path)"
                }
            }
            if ($adding -and !(Test-Path -LiteralPath (CheckedPath $payload $file.relative_path) -PathType Leaf)) {
                throw "Update omits $($file.relative_path). Remove the old installation first."
            }
        }
    }
    if (!$adding) {
        if ($Operation -eq 'Rollback' -and $record.generations.Count -lt 2) { throw 'No earlier generation. Use Remove to uninstall.' }
        $record.state = if ($Operation -eq 'Remove') { 'removing' } else { 'rolling_back' }
        Save-Installation
        do { Undo-Generation } while ($record.state -eq 'removing')
        Get-InstallationStatus
        return
    }

    # Earlier versions own only paths they actually changed. Identical reused
    # loader files still need explicit selection if a later version differs.
    if (Test-Path -LiteralPath (CheckedPath $payload ([IO.Path]::GetFileName($exe)))) { throw 'Payload cannot replace the selected executable.' }
    $next = [guid]::NewGuid().ToString('N')
    $arguments = @{ GameRoot=$game; DistributionRoot=$payload; SessionDirectory=(Get-Generation $next)
        ReplaceRelativePath=(@($owned) + $ReplaceRelativePath); InstallationGeneration=$next }
    $null = & $deploy -Operation Inspect @arguments
    $data = [IO.Path]::GetFileNameWithoutExtension($exe) + '_Data'
    $injector = 'BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll'
    if ((Test-Path -LiteralPath (Join-Path $game $data)) -or
        (Test-Path -LiteralPath (Join-Path $game 'GameAssembly.dll')) -or
        (Test-Path -LiteralPath (Join-Path $payload $injector))) {
        Assert-PlayerAdapter
    }
    Assert-Offline
    $record.generations += $next
    $record.state = 'preparing'
    Save-Installation
    try {
        # Publish the ownership boundary after receipt creation, before touching game files.
        $null = & $deploy -Operation Deploy @arguments -ReceiptReady {
            $record.state = 'deploying'
            Save-Installation
        }
    } catch {
        $failure = $_.Exception.Message
        Undo-Generation
        throw "Installation failed and the previous generation was restored. $failure"
    }
    $record.state = 'active'
    Save-Installation
    Get-InstallationStatus
} finally {
    $lock.Dispose()
}
