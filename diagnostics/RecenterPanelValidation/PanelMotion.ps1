function Get-PanelMovedPose([byte[]]$Original) {
    $pose = [Text.Encoding]::ASCII.GetString($Original).Trim() -split '\s+'
    if ($pose.Count -ne 6) { throw 'Expected a static six-axis simulator pose.' }
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $values = foreach ($cell in $pose) {
        $value = 0.0
        if (![double]::TryParse($cell,[Globalization.NumberStyles]::Float,$culture,[ref]$value) -or
            [double]::IsNaN($value) -or [double]::IsInfinity($value)) { throw 'Invalid simulator pose.' }
        $value
    }
    $x = $values[0] + .08
    if ([Math]::Abs(($x - $values[0]) - .08) -gt .0001) { throw 'Simulator pose exceeds translation precision.' }
    $pose[0] = $x.ToString('R',$culture)
    return ($pose -join ' ')
}

function Assert-PanelMotionTarget($Repo,$Isolation,$Attempt) {
    $receipt = Get-Content -LiteralPath (Join-Path $Attempt 'simulator-isolation.json') -Raw | ConvertFrom-Json
    $session = Get-PanelSimulatorConfig $Repo $Isolation.Overrides
    $server = @(Get-Process -Name vrserver -ErrorAction SilentlyContinue)
    $expectedPath = Join-Path $session.Overrides.Runtime 'bin\win64\vrserver.exe'
    if ($server.Count -ne 1 -or $server[0].Id -ne $receipt.serverPid -or
        $server[0].Path -ne $expectedPath -or
        $server[0].StartTime.ToUniversalTime().ToString('o') -ne $receipt.serverStartUtc -or
        $session.BootstrapHash -ne $receipt.bootstrapSha256 -or
        $session.DriverHash -ne $receipt.driverSha256 -or $session.PathsHash -ne $receipt.pathRegistrySha256) {
        throw 'Isolated simulator changed before panel motion.'
    }
    $null = Invoke-PanelDriverAudit $Repo $session $server[0].Id
    $pose = Join-Path $Repo 'diagnostics\test-hmd-driver\pose.txt'
    $file = Get-Item -LiteralPath $pose
    $activation = 'DIAGNOSTIC SIMULATED HMD activated. Pose file: ' + $pose.Replace('\','/')
    $log = Join-Path $session.Overrides.Logs 'vrserver.txt'
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        !(Select-String -LiteralPath $log -Pattern ([regex]::Escape($activation)+'\s*$') -Quiet)) {
        throw 'Simulator did not attest to this worktree pose file.'
    }
    return $pose
}

function Get-PanelPoseTarget($Path) {
    $file = Get-Item -LiteralPath $Path -ErrorAction Stop
    if ($file.PSIsContainer) { throw 'Expected a regular simulator pose file.' }
    for ($item = $file; $null -ne $item; $item = $(if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent })) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected pose path reparse point.' }
    }
    return $file
}

function Save-PanelMotionJournal($Path,$Journal,[byte[]]$Original,[byte[]]$Moved,$ElapsedMs) {
    $file = Get-PanelPoseTarget $Path
    $record = @{
        target=$file.FullName; creationUtcTicks=[string]$file.CreationTimeUtc.Ticks
        originalBytes=[Convert]::ToBase64String($Original); movedBytes=[Convert]::ToBase64String($Moved)
        command=[Text.Encoding]::ASCII.GetString($Moved); requestedDeltaMeters=.08; elapsedMs=$ElapsedMs
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json))
    $stream = [IO.File]::Open($Journal,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}

function Update-PanelPoseFromJournal($Path,$Journal,[switch]$Restore) {
    $record = Get-Content -LiteralPath $Journal -Raw | ConvertFrom-Json
    $original = [Convert]::FromBase64String($record.originalBytes)
    $moved = [Convert]::FromBase64String($record.movedBytes)
    if ([Text.Encoding]::ASCII.GetString($moved) -cne (Get-PanelMovedPose $original)) {
        throw 'Invalid pose journal motion.'
    }
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $file = Get-PanelPoseTarget $Path
        if ($file.FullName -cne $record.target -or [string]$file.CreationTimeUtc.Ticks -ne $record.creationUtcTicks) {
            throw 'Simulator pose file identity changed.'
        }
        try {
            $stream = [IO.File]::Open($file.FullName,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::Read)
            break
        } catch [IO.IOException] {
            if ($deadline.ElapsedMilliseconds -ge 1000) { throw }
            Start-Sleep -Milliseconds 25
        }
    }
    try {
        $identity = Get-PanelPoseTarget $Path
        if ([string]$identity.CreationTimeUtc.Ticks -ne $record.creationUtcTicks) { throw 'Simulator pose file identity changed.' }
        if ($stream.Length -gt [Math]::Max($original.Length,$moved.Length)) { throw 'Unexpected simulator pose bytes.' }
        $buffer = New-Object IO.MemoryStream
        try { $stream.CopyTo($buffer); $current = [Convert]::ToBase64String($buffer.ToArray()) }
        finally { $buffer.Dispose() }
        if ($Restore -and $current -ceq $record.originalBytes) { return }
        $expected = if ($Restore) { $record.movedBytes } else { $record.originalBytes }
        if ($current -cne $expected) { throw 'Unexpected simulator pose bytes.' }
        $replacement = if ($Restore) { $original } else { $moved }
        $stream.Position = 0
        $stream.Write($replacement,0,$replacement.Length)
        $stream.SetLength($replacement.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
}
