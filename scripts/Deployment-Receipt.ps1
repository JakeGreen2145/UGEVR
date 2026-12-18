#requires -Version 7.0
# Shared by transient deployments and persistent installation generations.
function FullDirectory([string]$Value) {
    return [IO.Path]::GetFullPath($Value).TrimEnd([IO.Path]::DirectorySeparatorChar)
}
function IsInside([string]$Path, [string]$Root) {
    return $Path.StartsWith($Root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
}
function CheckedPath([string]$Root, [string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative) -or $Relative.Contains(':')) {
        throw "Invalid relative deployment path: $Relative"
    }
    $path = [IO.Path]::GetFullPath((Join-Path $Root $Relative))
    if (-not (IsInside $path $Root)) { throw "Deployment path escapes its root: $Relative" }
    $part = $path
    while ($part.Length -ge $Root.Length) {
        if (Test-Path -LiteralPath $part) {
            if ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Deployment cannot cross a reparse point: $part"
            }
        }
        if ($part -eq $Root) { break }
        $part = Split-Path $part -Parent
    }
    return $path
}
function FileHash([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Scalar($Value) {
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [bool]) { return $Value.ToString().ToLowerInvariant() }
    if ($Value -is [int] -or $Value -is [long]) { return [string]$Value }
    return ConvertTo-Json -InputObject ([string]$Value) -Compress
}
function AtomicText([string]$Path, [string]$Text) {
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, $Text, [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temporary, $Path, $true)
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    }
}
function WriteReceipt($Receipt, [string]$Path) {
    $lines = [Collections.Generic.List[string]]::new()
    foreach ($key in @('schema_version','deployment_id','game_root','distribution_root','state')) {
        $lines.Add($key + ': ' + (Scalar $Receipt[$key]))
    }
    if ($Receipt.ContainsKey('installation_generation')) {
        $lines.Add('installation_generation: ' + (Scalar $Receipt.installation_generation))
    }
    $lines.Add('files:')
    foreach ($file in $Receipt.files) {
        $lines.Add('  - relative_path: ' + (Scalar $file.relative_path))
        foreach ($key in @('deployed_sha256','original_sha256','backup_path','temporary_path','owned','restore_state')) {
            $lines.Add('    ' + $key + ': ' + (Scalar $file[$key]))
        }
    }
    $lines.Add('directories:')
    foreach ($directory in $Receipt.directories) { $lines.Add('  - ' + (Scalar $directory)) }
    AtomicText $Path (($lines -join "`n") + "`n")
}
function ReadReceipt([string]$Path) {
    # Read only the versioned YAML subset emitted here, not arbitrary YAML.
    if ((Get-Item -LiteralPath $Path).Length -gt 8MB) { throw 'Deployment receipt exceeds size limit.' }
    $receipt = @{ files = [Collections.Generic.List[hashtable]]::new(); directories = [Collections.Generic.List[string]]::new() }
    $section = ''; $file = $null
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ($line -match '^(files|directories):$') { $section = $Matches[1]; continue }
        if ($line -match '^([a-z_][a-z_0-9]*): (.+)$') {
            if ($section -or $receipt.ContainsKey($Matches[1])) { throw 'Invalid receipt header.' }
            $receipt[$Matches[1]] = ConvertFrom-Json -InputObject $Matches[2] -NoEnumerate
        } elseif ($section -eq 'files' -and $line -match '^  - relative_path: (.+)$') {
            $file = @{ relative_path = ConvertFrom-Json -InputObject $Matches[1] -NoEnumerate }
            $receipt.files.Add($file)
        } elseif ($section -eq 'files' -and $file -and $line -match '^    ([a-z_][a-z_0-9]*): (.+)$') {
            if ($file.ContainsKey($Matches[1])) { throw 'Duplicate receipt field.' }
            $file[$Matches[1]] = ConvertFrom-Json -InputObject $Matches[2] -NoEnumerate
        } elseif ($section -eq 'directories' -and $line -match '^  - (.+)$') {
            $receipt.directories.Add([string](ConvertFrom-Json -InputObject $Matches[1] -NoEnumerate))
        } elseif ($line.Trim()) { throw ('Unsupported receipt syntax: ' + $line) }
    }
    if ($receipt.schema_version -ne 1 -or $receipt.deployment_id -notmatch '^[0-9a-f]{32}$') { throw 'Unsupported deployment receipt.' }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $receipt.files) {
        foreach ($key in @('relative_path','deployed_sha256','original_sha256','backup_path','temporary_path','owned','restore_state')) {
            if (-not $file.ContainsKey($key)) { throw "Missing receipt field: $key" }
        }
        if ($file.deployed_sha256 -notmatch '^[0-9a-f]{64}$' -or ($null -ne $file.original_sha256 -and $file.original_sha256 -notmatch '^[0-9a-f]{64}$') -or $file.owned -isnot [bool]) { throw 'Invalid receipt file identity.' }
        if (-not $seen.Add($file.relative_path) -or $file.backup_path -ne ('backups/'+$file.relative_path) -or $file.temporary_path -ne ($file.relative_path+'.ugevr-'+$receipt.deployment_id+'.tmp')) { throw 'Invalid receipt ownership paths.' }
    }
    return $receipt
}
function Summary($Receipt, [string]$ReceiptPath) {
    foreach ($key in @('schema_version','deployment_id','state','game_root')) { $key + ': ' + (Scalar $Receipt[$key]) }
    'receipt_path: ' + (Scalar $ReceiptPath)
    'owned_files: ' + @($Receipt.files | Where-Object owned).Count
    'reused_files: ' + @($Receipt.files | Where-Object { -not $_.owned }).Count
}
function RestoreReceipt($Receipt, [string]$ReceiptPath, [string]$Root, [string]$SessionRoot) {
    $Receipt.state = 'restoring'; WriteReceipt $Receipt $ReceiptPath
    $conflicts = [Collections.Generic.List[string]]::new()
    foreach ($file in $Receipt.files) {
        if (-not $file.owned) { continue }
        $target = CheckedPath $Root $file.relative_path
        $backup = CheckedPath $SessionRoot $file.backup_path
        $temporary = CheckedPath $Root $file.temporary_path
        $current = FileHash $target
        if ($current -eq $file.original_sha256) {
            $file.restore_state = 'restored'
        } elseif ($current -eq $file.deployed_sha256) {
            if ($null -ne $file.original_sha256) {
                if ((FileHash $backup) -ne $file.original_sha256) {
                    $conflicts.Add($file.relative_path); $file.restore_state = 'backup_conflict'; continue
                }
                if (Test-Path -LiteralPath $temporary) {
                    $staged = FileHash $temporary
                    if ($staged -ne $file.deployed_sha256 -and $staged -ne $file.original_sha256) {
                        $conflicts.Add($file.temporary_path); $file.restore_state = 'external_change'; continue
                    }
                }
                Copy-Item -LiteralPath $backup -Destination $temporary -Force
                if ((FileHash $temporary) -ne $file.original_sha256 -or (FileHash $target) -ne $file.deployed_sha256) {
                    $conflicts.Add($file.relative_path); $file.restore_state = 'external_change'; continue
                }
                [IO.File]::Move($temporary, $target, $true)
            } else {
                Remove-Item -LiteralPath $target -Force
            }
            $file.restore_state = 'restored'
        } else {
            $conflicts.Add($file.relative_path); $file.restore_state = 'external_change'
        }
        # A reserved temporary file is only removed if its content still belongs to this deployment.
        if (Test-Path -LiteralPath $temporary) {
            $temporaryHash = FileHash $temporary
            if ($temporaryHash -eq $file.deployed_sha256 -or ($null -ne $file.original_sha256 -and $temporaryHash -eq $file.original_sha256)) {
                Remove-Item -LiteralPath $temporary -Force
            } else { $conflicts.Add($file.temporary_path) }
        }
        WriteReceipt $Receipt $ReceiptPath
    }
    foreach ($relative in @($Receipt.directories | Sort-Object { $_.Length } -Descending)) {
        $directory = CheckedPath $Root $relative
        if ((Test-Path -LiteralPath $directory -PathType Container) -and @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0) {
            Remove-Item -LiteralPath $directory -Force
        }
    }
    $Receipt.state = if ($conflicts.Count) { 'conflict' } else { 'restored' }
    WriteReceipt $Receipt $ReceiptPath
    if ($conflicts.Count) { throw ('Restoration preserved changed files: ' + ($conflicts -join ', ')) }
}
