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
        $session.ConfigHash -ne $receipt.configSha256 -or $session.PathsHash -ne $receipt.pathRegistrySha256) {
        throw 'Isolated simulator changed before panel motion.'
    }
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

function Write-PanelPose($Path,[byte[]]$Bytes) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try { [IO.File]::WriteAllBytes($Path,$Bytes); return }
        catch [IO.IOException] {
            if ($deadline.ElapsedMilliseconds -ge 1000) { throw }
            Start-Sleep -Milliseconds 25
        }
    }
}
