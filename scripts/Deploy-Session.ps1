#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Deploy','Restore','Inspect')][string]$Operation,
    [Parameter(Mandatory)][string]$GameRoot,
    [Parameter(Mandatory)][string]$SessionDirectory,
    [string]$DistributionRoot,
    [string[]]$ReplaceRelativePath = @(),
    [int]$ExpectedGameProcessId = 0,
    [ValidatePattern('^[0-9a-f]{32}$')][string]$InstallationGeneration,
    [scriptblock]$ReceiptReady
)
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'Deployment-Receipt.ps1')

$root = FullDirectory $GameRoot
$sessionRoot = FullDirectory $SessionDirectory
if ($root -eq ([IO.Path]::GetPathRoot($root)).TrimEnd([IO.Path]::DirectorySeparatorChar)) { throw 'A drive root is not a game directory.' }
if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw 'Game root must exist.' }
$null = CheckedPath $root '.ugevr-path-check'
if ($sessionRoot -eq $root -or (IsInside $sessionRoot $root)) { throw 'Session receipts must be outside the game root.' }
if ($ExpectedGameProcessId -gt 0 -and (Get-Process -Id $ExpectedGameProcessId -ErrorAction SilentlyContinue)) { throw 'The selected game process is still running.' }
$receiptPath = Join-Path $sessionRoot 'deployment-receipt.yaml'
$null = CheckedPath $sessionRoot 'deployment-receipt.yaml'
if ($Operation -eq 'Restore') {
    $receipt = ReadReceipt $receiptPath
    if ($receipt.ContainsKey('installation_generation')) { throw 'Use Manage-Installation for persistent receipts.' }
    if ((FullDirectory $receipt.game_root) -ne $root) { throw 'Receipt game root differs from the selected game root.' }
    RestoreReceipt $receipt $receiptPath $root $sessionRoot
    Summary $receipt $receiptPath
    return
}
if (-not $DistributionRoot) { throw 'Pass a prepared distribution directory.' }
$distribution = FullDirectory $DistributionRoot
if (-not (Test-Path -LiteralPath $distribution -PathType Container)) { throw 'Distribution root must exist.' }
if ($distribution -eq $root -or (IsInside $distribution $root) -or $sessionRoot -eq $distribution -or (IsInside $sessionRoot $distribution)) { throw 'Distribution, game and session roots must be separate.' }
$null = CheckedPath $distribution '.ugevr-path-check'
$receipt = @{ schema_version=1; deployment_id=[guid]::NewGuid().ToString('N'); game_root=$root; distribution_root=$distribution; state='prepared'; files=[Collections.Generic.List[hashtable]]::new(); directories=[Collections.Generic.List[string]]::new() }
if ($InstallationGeneration) {
    if ((Split-Path $sessionRoot -Leaf) -cne $InstallationGeneration) { throw 'Wrong installation generation directory.' }
    $receipt.installation_generation = $InstallationGeneration
}
$selected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($relative in $ReplaceRelativePath) { $full = CheckedPath $root $relative; $null = $selected.Add([IO.Path]::GetRelativePath($root,$full)) }
$conflicts = [Collections.Generic.List[string]]::new()
foreach ($sourceFile in @(Get-ChildItem -LiteralPath $distribution -Recurse -File -Force | Sort-Object FullName)) {
    $relative = [IO.Path]::GetRelativePath($distribution,$sourceFile.FullName)
    $source = CheckedPath $distribution $relative
    $target = CheckedPath $root $relative
    if (Test-Path -LiteralPath $target -PathType Container) { throw "Target is a directory: $relative" }
    $deployedHash = FileHash $source; $originalHash = FileHash $target
    if ($null -ne $originalHash -and $originalHash -ne $deployedHash -and -not $selected.Contains($relative)) { $conflicts.Add($relative) }
    $receipt.files.Add(@{ relative_path=$relative; deployed_sha256=$deployedHash; original_sha256=$originalHash; backup_path=('backups/'+$relative); temporary_path=($relative+'.ugevr-'+$receipt.deployment_id+'.tmp'); owned=($deployedHash -ne $originalHash); restore_state='pending' })
}
if (-not $receipt.files.Count) { throw 'Distribution contains no files.' }
# An existing loader is reusable only when its configuration and core match the selected distribution.
$loader = CheckedPath $root 'winhttp.dll'
# The native payload owns only the version proxy and private UGEVR binaries.
# A mixed tree must never bypass the existing Mono loader checks.
$nativePaths = @('version.dll','UGEVR/UgevrIl2CppPlayer.dll','UGEVR/UgevrIl2CppStereoRuntime.dll','UGEVR/openvr_api.dll')
$entries = @($receipt.files | ForEach-Object { $_.relative_path.Replace('\','/') })
$native = !($nativePaths | Where-Object { $_ -notin $entries }) -and
    !($entries | Where-Object { $_ -notin $nativePaths -and $_ -ne 'UGEVR/UGEVR.OpenXR.dll' -and
        $_ -notmatch '^[^/]+_Data/Plugins/x86(?:_64)?/UgevrUnityD3D12\.dll$' })
if ($native -and ($receipt.files | Where-Object { $_.owned -and $null -ne $_.original_sha256 })) {
    throw 'Native IL2CPP deployment will not replace existing files.'
}
if (!$native -and (Test-Path -LiteralPath $loader)) {
    foreach ($relative in @('winhttp.dll','doorstop_config.ini','BepInEx/core/BepInEx.dll')) {
        $source = CheckedPath $distribution $relative; $target = CheckedPath $root $relative
        if ((FileHash $source) -eq $null) { throw "Distribution cannot supply the existing loader component: $relative" }
        if ((FileHash $source) -ne (FileHash $target)) {
            if (-not $selected.Contains([IO.Path]::GetRelativePath($root,$target))) { $conflicts.Add($relative) }
        }
    }
}
if ($conflicts.Count) { throw ('Explicit conflict selection required: ' + (($conflicts | Sort-Object -Unique) -join ', ')) }
if ($Operation -eq 'Inspect') { Summary $receipt $receiptPath; return }
if (Test-Path -LiteralPath $receiptPath) { throw 'Session already has a deployment receipt. Restore it before deploying again.' }
$null = New-Item -ItemType Directory -Force -Path $sessionRoot
$receipt.state='deploying'; WriteReceipt $receipt $receiptPath
try {
    if ($ReceiptReady) { & $ReceiptReady }
    foreach ($file in $receipt.files) {
        if (-not $file.owned) { $file.restore_state='reused'; continue }
        $source = CheckedPath $distribution $file.relative_path
        $target = CheckedPath $root $file.relative_path
        $backup = CheckedPath $sessionRoot $file.backup_path
        $temporary = CheckedPath $root $file.temporary_path
        if ((FileHash $target) -ne $file.original_sha256 -or (FileHash $source) -ne $file.deployed_sha256) { throw 'Files changed after preflight.' }
        if ($null -ne $file.original_sha256) {
            $null=New-Item -ItemType Directory -Force -Path (Split-Path $backup -Parent)
            Copy-Item -LiteralPath $target -Destination $backup
            if ((FileHash $backup) -ne $file.original_sha256) { throw 'Backup verification failed.' }
        }
        $missing = [Collections.Generic.List[string]]::new()
        $directory=Split-Path $target -Parent
        while ($directory -ne $root -and -not (Test-Path -LiteralPath $directory)) {
            $missing.Add([IO.Path]::GetRelativePath($root,$directory)); $directory=Split-Path $directory -Parent
        }
        foreach ($relative in $missing) { if (-not $receipt.directories.Contains($relative)) { $receipt.directories.Add($relative) } }
        WriteReceipt $receipt $receiptPath
        $null=New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent)
        Copy-Item -LiteralPath $source -Destination $temporary
        if ((FileHash $temporary) -ne $file.deployed_sha256) { throw 'Deployment copy verification failed.' }
        [IO.File]::Move($temporary,$target,$true)
        $file.restore_state='deployed'; WriteReceipt $receipt $receiptPath
    }
    $receipt.state='active'; WriteReceipt $receipt $receiptPath
} catch {
    $deploymentError=$_.Exception.Message
    try { RestoreReceipt $receipt $receiptPath $root $sessionRoot }
    catch { throw ('Deployment failed: '+$deploymentError+'. Cleanup also needs attention: '+$_.Exception.Message) }
    throw ('Deployment failed and owned files were restored: '+$deploymentError)
}
Summary $receipt $receiptPath
