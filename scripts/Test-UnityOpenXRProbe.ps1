# Only the exclusive runtime worker may select -RunPlayer.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$RunPlayer,
    [switch]$SessionLoss,
    [ValidateSet('change','overlap')][string]$LocalSpace,
    [ValidateSet('Linear','Gamma')][string]$ColorSpace,
    [string]$InjectorArchive,
    [string]$ArchiveSha256,
    [switch]$MatchedDepth,
    [switch]$ScaledDepth,
    [switch]$FocusCycle,
    [switch]$SleepCycle,
    [switch]$RestartCycle,
    [switch]$ResizeCycle,
    [switch]$EdgeOcclusion,
    [switch]$ActionClient,
    [ValidateSet('Touch','Index',IgnoreCase=$false)][string]$JitterProfile,
    [switch]$LocalActionClient,
    [switch]$BindingClient,
    [switch]$PoseClient
)
$ErrorActionPreference = 'Stop'
if ($JitterProfile) {
    if ($LocalActionClient -or $BindingClient -or $ActionClient) { throw 'Choose only one action recipient.' }
    $LocalActionClient = $true
}
if ($SleepCycle -and (!$RunPlayer -or !$InjectorArchive -or !$ArchiveSha256 -or $FocusCycle -or
    $RestartCycle -or $ResizeCycle -or $SessionLoss -or $LocalSpace -or $ColorSpace -or $EdgeOcclusion -or
    $MatchedDepth -or $ScaledDepth -or $ActionClient -or $BindingClient -or $LocalActionClient -or $PoseClient)) {
    throw 'SleepCycle requires a standalone pinned injector with no other probe mode.'
}
if ($ScaledDepth) {
    if ($MatchedDepth) { throw 'Choose either baseline or scaled depth.' }
    $MatchedDepth = $true
}
if ($BindingClient) {
    if ($ActionClient -or $LocalActionClient) { throw 'Choose either bindings or another action probe.' }
    $ActionClient = $true
}
if ($LocalActionClient) {
    if ($ActionClient) { throw 'Choose either the recording or local component recipient.' }
    # Share the exact scripted loader, isolation checks and passive process custody.
    $ActionClient = $true
}
if ($MatchedDepth -and (!$RunPlayer -or !$InjectorArchive -or $SessionLoss -or $LocalSpace -or
    $ColorSpace -or $FocusCycle -or $RestartCycle -or $ResizeCycle -or $EdgeOcclusion -or
    $PoseClient -or $ActionClient)) {
    throw 'Matched depth requires the baseline packaged player and its pinned archive.'
}
if ($ActionClient -and (!$RunPlayer -or !$InjectorArchive -or !$ArchiveSha256 -or $PoseClient -or
    $EdgeOcclusion -or $SessionLoss -or $ColorSpace -or $LocalSpace -or $FocusCycle -or $RestartCycle -or $ResizeCycle -or
    $MatchedDepth)) {
    throw 'Use ActionClient only with the pinned standalone scripted action package.'
}
if ($PoseClient -and (!$RunPlayer -or !$InjectorArchive -or $LocalSpace -ne 'change' -or
    $EdgeOcclusion -or $SessionLoss -or $ColorSpace -or $FocusCycle -or $RestartCycle -or $ResizeCycle)) {
    throw 'Use PoseClient only with the packaged LOCAL change probe and its pinned archive.'
}
if ($EdgeOcclusion -and (!$RunPlayer -or !$InjectorArchive -or $SessionLoss -or $LocalSpace -or
    $ColorSpace -or $FocusCycle -or $RestartCycle -or $ResizeCycle)) {
    throw 'Use EdgeOcclusion with the baseline packaged player and its pinned archive.'
}
if (($FocusCycle -and $RestartCycle) -or ($ResizeCycle -and ($FocusCycle -or $RestartCycle))) { throw 'Select a single probe cycle.' }
if ($SessionLoss -and !$InjectorArchive) { throw 'Session loss requires the packaged injector.' }
if ($LocalSpace -and (!$InjectorArchive -or $SessionLoss -or $ColorSpace)) {
    throw 'LOCAL checks require a separate packaged injector run.'
}
if ($ColorSpace) {
    if ($SessionLoss -or !$InjectorArchive) { throw 'Color checks require a separate packaged injector run.' }
    $ColorSpace = if ($ColorSpace -eq 'Linear') { 'Linear' } else { 'Gamma' }
}
if ($InjectorArchive -or $ArchiveSha256) {
    if (!$InjectorArchive -or $ArchiveSha256 -notmatch '^[0-9a-f]{64}$' -or
        (Get-FileHash -LiteralPath $InjectorArchive).Hash -ne $ArchiveSha256 -or
        $FocusCycle -or $RestartCycle -or $ResizeCycle -or $env:UGEVR_SESSION_ID) {
        throw 'Use one verified injector archive and its SHA256 without a cycle or existing controller session.'
    }
    $InjectorArchive = (Resolve-Path -LiteralPath $InjectorArchive).ProviderPath
}
$repo = Split-Path $PSScriptRoot -Parent
$source = Join-Path $repo 'diagnostics\UnityOpenXR'
$edgeSources = @('EdgeOcclusionProbe.cs','EdgeOcclusionOracle.cs')
$Editor = (Resolve-Path -LiteralPath $Editor).ProviderPath
$managed = Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
$run = 'unity-openxr-' + [guid]::NewGuid().ToString('N')
$project = Join-Path $repo "build\$run"
$logs = Join-Path $repo "evidence\$run"
$player = Join-Path $project 'Player'
$canRemove = $true

function Get-ActionStartUtc($child) {
    $child.StartTime.ToUniversalTime().ToString('o')
}

function Invoke-ProbeProcess($file, $options, $log, $seconds) {
    $working = if ($file -eq "$player\Probe.exe") { $player } else { $project }
    if ($ActionClient -or $ScaledDepth -or $SleepCycle) {
        # Keep the stage on any uncertainty, including failure to persist ownership.
        if (!$script:canRemove) { throw 'Previous action process unresolved or failed. Keep lease.' }
        $script:canRemove = $false
        $path = (Resolve-Path -LiteralPath $file).ProviderPath
        $record = [ordered]@{ run = $run; path = $path; project = $project; log = $log; seconds = $seconds }
        $record | ConvertTo-Json | Out-File -LiteralPath "$log.intent.json" -Encoding UTF8 -NoClobber
        $start = New-Object Diagnostics.ProcessStartInfo
        $start.FileName = $path
        $start.WorkingDirectory = $working
        $start.Arguments = ($options + @('-logFile', ('"' + $log + '"'))) -join ' '
        $start.UseShellExecute = $false
        $start.WindowStyle = 'Hidden'
        $start.CreateNoWindow = $true
        $child = [Diagnostics.Process]::Start($start)
        try {
            try {
                $record.pid = $child.Id
                $record.startUtc = Get-ActionStartUtc $child
                if (!$record.startUtc) { throw 'Missing process start time' }
                $record | ConvertTo-Json | Out-File -LiteralPath "$log.owned.json" -Encoding UTF8 -NoClobber
            } catch {
                # Without a durable identity, never hand off a possibly live child.
                $record.status = 'ownership-failed'
                $record.failure = $_.Exception.Message
                try {
                    [Console]::Error.WriteLine("Ownership failed for $log. Keep lease. Waiting for natural exit.")
                    $record | ConvertTo-Json | Out-File -LiteralPath "$log.failure.json" -Encoding UTF8 -NoClobber
                } catch {
                    [Console]::Error.WriteLine("Cannot record ownership failure for $log : $_")
                } finally {
                    $child.WaitForExit()
                }
                throw "Action ownership failed for $log. Keep lease and reconcile. $($record.failure)"
            }
            if (!$child.WaitForExit($seconds * 1000)) {
                $record.status = 'timeout'
                $record | ConvertTo-Json | Out-File -LiteralPath "$log.outcome.json" -Encoding UTF8 -NoClobber
                throw "Action probe timed out. Keep lease and reconcile PID $($child.Id) using $log.owned.json. Retained $project"
            }
            $record.exitCode = $child.ExitCode
            if ($record.exitCode -isnot [int]) { throw "Missing numeric exit for $log" }
            $record.status = 'exited'
            $record | ConvertTo-Json | Out-File -LiteralPath "$log.outcome.json" -Encoding UTF8 -NoClobber
            $script:canRemove = $record.exitCode -eq 0
            return $record.exitCode
        } finally {
            $child.Dispose()
        }
    }
    $process = Start-Process -FilePath $file -WorkingDirectory $working -WindowStyle Hidden -PassThru -ArgumentList (
        $options + @('-logFile', ('"' + $log + '"')))
    if (!$process.WaitForExit($seconds * 1000)) {
        $script:canRemove = $false
        $process.Kill()
        [void]$process.WaitForExit(5000)
        throw "Probe timed out. Retained $project and $log"
    }
    return $process.ExitCode
}

if (!$RunPlayer) {
    $refs = @("$managed\UnityEditor.dll", "$managed\UnityEngine\UnityEngine.CoreModule.dll",
        "$managed\UnityEngine\UnityEngine.PhysicsModule.dll", "$managed\UnityEngine\UnityEngine.dll") |
        ForEach-Object { "/reference:$_" }
    $out = Join-Path ([IO.Path]::GetTempPath()) "$run.exe"
    try {
        $edgePaths = $edgeSources | ForEach-Object { Join-Path $source $_ }
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror "/out:$out" @refs @edgePaths "$source\OpenXRProbe.cs" "$source\BuildOpenXRProbe.cs" "$repo\tests\OpenXRProbeRefusalContract.cs"
        if ($LASTEXITCODE) { throw 'Probe reference compilation failed' }
        & $out
        if ($LASTEXITCODE) { throw 'Probe refusal observation check failed' }
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror "/out:$out" @refs @edgePaths "$source\OpenXRProbe.cs" "$source\OpenXRScaleProbe.cs" "$source\BuildOpenXRProbe.cs" "$repo\tests\OpenXRProbeRefusalContract.cs"
        if ($LASTEXITCODE) { throw 'Scaled depth probe reference compilation failed' }
        Write-Output 'Editor and player references compiled. No Unity execution.'
    } finally {
        if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out }
    }
    return
}

$loaderBuilder = (Resolve-Path -LiteralPath "$PSScriptRoot\Build-OpenXRProbeLoader.ps1").ProviderPath
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1"
New-Item -ItemType Directory -Path $logs,$project | Out-Null
try {
    $assets = Join-Path $project 'Assets'
    New-Item -ItemType Directory -Path "$assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
    '{"dependencies":{"com.unity.modules.physics":"1.0.0","com.unity.modules.imgui":"1.0.0","com.unity.modules.ui":"1.0.0","com.unity.modules.imageconversion":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
    'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
    Copy-Item -LiteralPath "$source\OpenXRProbe.cs" -Destination $assets
    if ($SleepCycle) { Copy-Item -LiteralPath "$source\Sleep\OpenXRSleepEyes.cs" -Destination $assets }
    if ($ScaledDepth) { Copy-Item -LiteralPath "$source\OpenXRScaleProbe.cs" -Destination $assets }
    foreach ($name in $edgeSources) { Copy-Item -LiteralPath "$source\$name" -Destination $assets }
    Copy-Item -LiteralPath "$source\BuildOpenXRProbe.cs" -Destination "$assets\Editor"
    if ($EdgeOcclusion) {
        New-Item -ItemType Directory -Path "$assets\Resources" | Out-Null
        Copy-Item -LiteralPath "$source\EdgeOcclusion.shader" -Destination "$assets\Resources"
    }
    if ($ColorSpace) { Copy-Item -LiteralPath "$source\ProbeColor.shader" -Destination $assets }
    & $loaderBuilder -OutputDirectory "$project\loader" -MatchedDepth:$MatchedDepth -ActionClient:$ActionClient -ScaledDepth:$ScaledDepth
    if ($InjectorArchive) {
        Expand-Archive -LiteralPath $InjectorArchive -DestinationPath "$project\package"
        $payload = "$project\package\payload"
        if (!(Test-Path -LiteralPath "$payload\UGEVR.OpenXR.dll") -or
            (Get-ChildItem -LiteralPath $payload -Filter openxr_loader.dll -Recurse)) { throw 'Invalid OpenXR package' }
        if ($ActionClient -and (Get-Content "$project\package\distribution.yaml") -cnotcontains 'openxr_scripted_actions: "paired-v1"') {
            throw 'Missing action host package marker.'
        }
        if ($BindingClient) {
            $controller = "$project\package\controller\UGEVR.Controller.dll"
            $selection = & "$source\SelectBindings.ps1" -Controller $controller -Stage "$project\binding-fixture"
            if ($selection -cne '-ugevrActionBindings=v1/steam:1001/5/a') { throw 'Unexpected controller argument' }
        }
        if ($LocalActionClient) {
            # Older recording-only packages have the same marker. Check the actual API before starting Unity.
            & "$source\BuildLocalActionObserver.ps1" -Injector "$payload\BepInEx\plugins\UnityVRInjector\UnityVRInjector.dll" `
                -Core "$payload\BepInEx\core\BepInEx.dll" -Output "$project\LocalActionObserver.dll" -Jitter:([bool]$JitterProfile) -UnityManaged "$managed\UnityEngine"
        }
        Copy-Item -LiteralPath "$project\package\distribution.yaml" -Destination $logs
    } else {
        & "$PSScriptRoot\Build-OpenXRD3D11Host.ps1" -Tools $tools -OutputDirectory "$project\host"
    }
    $editorArgs = @('-batchmode','-quit','-projectPath',('"' + $project + '"'),'-executeMethod','BuildOpenXRProbe.Build')
    if ($MatchedDepth) { $editorArgs += @('-force-d3d11','-ugevrBuildDepth') }
    if ($ColorSpace) { $editorArgs += @('-ugevrBuildColor',$ColorSpace) }
    $editorExit = Invoke-ProbeProcess $Editor $editorArgs "$logs\editor.log" 240

    if ($editorExit -ne 0) { throw "Editor exit $editorExit. See $logs\editor.log" }

    $hashes = [ordered]@{}
    $binaries = @("$project\loader\openxr_loader.dll")
    if ($InjectorArchive) {
        # Omit both OpenVR binaries so an accidental fallback cannot initialize SteamVR.
        foreach ($name in 'BepInEx','doorstop_config.ini','winhttp.dll','.doorstop_version') {
            Copy-Item -LiteralPath "$payload\$name" -Destination $player -Recurse -Force
        }
        $plugin = "$player\BepInEx\plugins\UnityVRInjector\UnityVRInjector.dll"
        $hashes['UnityVRInjector.dll'] = (Get-FileHash -LiteralPath $plugin).Hash
        $hashes['winhttp.dll'] = (Get-FileHash -LiteralPath "$player\winhttp.dll").Hash
        if ($BindingClient) {
            $config = "$player\BepInEx\config\dev.codex.unityvrinjector.cfg"
            if (Test-Path -LiteralPath $config) { throw 'Expected unconfigured binding fixture' }
            '[Input]','OpenXRBindingGameId = steam:1001' | Set-Content -Encoding ASCII -LiteralPath $config
            foreach ($path in $controller,$config,"$source\SelectBindings.ps1","$source\ReadBindings.ps1",
                "$source\Bindings\Program.cs","$source\Bindings\Selection.csproj","$project\binding-fixture\bin\Release\net10.0\Selection.dll") {
                $hashes[(Split-Path $path -Leaf)] = (Get-FileHash -LiteralPath $path).Hash
            }
        }
        if ($LocalActionClient) {
            $binaries += "$project\LocalActionObserver.dll"
            $config = "$player\BepInEx\config\dev.codex.unityvrinjector.cfg"
            if (Test-Path -LiteralPath $config) { throw 'Expected an unconfigured local probe.' }
            '[Input]','EnableOpenXRLocalPlayer = true' | Set-Content -Encoding ASCII -LiteralPath $config
            $inputs = @($config,"$source\BuildLocalActionObserver.ps1")
            if ($JitterProfile) {
                $inputs += "$source\WestConfirmObserver.cs","$source\ReadWestConfirmHost.ps1","$repo\tests\OpenXRBindings\ReadWestConfirmJitter.ps1"
            } else { $inputs += "$source\LocalActionObserver.cs","$source\ReadLocalActions.ps1" }
            foreach ($path in $inputs) {
                $hashes[(Split-Path $path -Leaf)] = (Get-FileHash -LiteralPath $path).Hash
            }
        }
        if ($PoseClient) {
            $observer = "$player\BepInEx\plugins\PoseObserver"
            & "$source\BuildPoseObserver.ps1" -Payload $payload -OutputDirectory $observer -UnityManaged "$managed\UnityEngine"
            $config = "$player\BepInEx\config\dev.codex.unityvrinjector.cfg"
            if (Test-Path -LiteralPath $config) { throw 'Expected no preconfigured injector in the private probe.' }
            '[Extensions]','EnablePoseHost = true' | Set-Content -Encoding ASCII -LiteralPath $config
            foreach ($path in "$observer\PoseObserver.dll","$observer\UGEVR.Pose.dll",$config,
                "$source\PoseObserver.cs","$repo\sdk\examples\OpenVrPoseRegistration.cs") {
                $hashes[(Split-Path $path -Leaf)] = (Get-FileHash -LiteralPath $path).Hash
            }
        }
        $binaries += "$payload\UGEVR.OpenXR.dll"
    } else {
        & dotnet build "$repo\src\UnityVRInjector.csproj" -c Release -t:Rebuild "-p:GameManaged=$player\Probe_Data\Managed" -o "$project\managed"
        if ($LASTEXITCODE) { throw 'Managed injector build failed' }
        $binaries += @("$project\host\UGEVR.OpenXR.dll","$project\managed\UnityVRInjector.dll")
    }
    foreach ($binary in $binaries) {
        $name = Split-Path $binary -Leaf
        $target = Join-Path $player $name
        [IO.File]::Copy($binary, $target, $false)
        $hashes[$name] = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    }
    $log = "$logs\player.log"
    $options = @('-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480')
    if ($SessionLoss -or $ColorSpace -or $LocalSpace -or $EdgeOcclusion -or $MatchedDepth -or $ActionClient -or $SleepCycle) {
        if ($SleepCycle) {
            $options += '-ugevrSleepCycle'
            $hashes['sleepEyesSource'] = (Get-FileHash -LiteralPath "$assets\OpenXRSleepEyes.cs").Hash
        }
        if ($ActionClient) {
            $options += '-ugevrPairedActions'
            if ($BindingClient) { $options += @('-ugevrProbeBindings',$selection) }
            if ($LocalActionClient) { $options += '-ugevrLocalActionClient' }
            if ($JitterProfile) { $options += @('-ugevrProbeJitter',$JitterProfile) }
            $hashes['actionSource'] = (Get-FileHash -LiteralPath "$repo\tests\native\OpenXRActionScript.h").Hash
        }
        if ($SessionLoss) { $options += '-ugevrSessionLoss' }
        if ($LocalSpace) { $options += @('-ugevrLocal',$LocalSpace) }
        if ((Get-FileHash -LiteralPath $InjectorArchive).Hash -ne $ArchiveSha256 -or
            (Get-ChildItem -LiteralPath $player -Recurse -File | Where-Object Name -in 'openvr_api.dll','UnityVRRenderBridge.dll')) {
            throw 'Archive changed or an OpenVR binary is present.'
        }
        foreach ($path in 'Probe.exe','UnityPlayer.dll','Probe_Data\Managed\Assembly-CSharp.dll') {
            $hashes[$path] = (Get-FileHash -LiteralPath "$player\$path").Hash
        }
        $hashes['observerSource'] = (Get-FileHash -LiteralPath "$assets\OpenXRProbe.cs").Hash
        $hashes['loaderSource'] = (Get-FileHash -LiteralPath "$repo\tests\native\OpenXRProbeLoader.cpp").Hash
    }
    if ($MatchedDepth) {
        . "$PSScriptRoot\Read-UnityMatchedDepthEvidence.ps1"
        $editorIdentity = Read-MatchedDepthUnityIdentity "$logs\editor.log"
        $editorIdentity.shader = Read-OpenXRDepthShader "$logs\editor.log" editor
        $hashes['builderSource'] = (Get-FileHash -LiteralPath "$assets\Editor\BuildOpenXRProbe.cs").Hash
        $options += @('-force-driver-type-warp','-ugevrDepth')
        if ($ScaledDepth) {
            $options += @('-ugevrDepthCheck=0.05,10,reversed','-ugevrDepthScale=1.25')
            $hashes['scaleObserver'] = (Get-FileHash -LiteralPath "$assets\OpenXRScaleProbe.cs").Hash
        }
        $hashes['depthSource'] = (Get-FileHash -LiteralPath "$repo\tests\native\OpenXRDepthProbe.h").Hash
    }
    if ($EdgeOcclusion) {
        $options += '-ugevrEdgeOcclusion'
        foreach ($name in $edgeSources) { $hashes[$name] = (Get-FileHash -LiteralPath "$assets\$name").Hash }
        $hashes['EdgeOcclusion.shader'] = (Get-FileHash -LiteralPath "$assets\Resources\EdgeOcclusion.shader").Hash
    }
    if ($FocusCycle) { $options += '-ugevrFocusCycle' }
    if ($RestartCycle) { $options += '-ugevrRestartCycle' }
    if ($ResizeCycle) { $options += '-ugevrResizeCycle' }
    if ($InjectorArchive) { $options += @('-ugevrOpenXR', ('"' + "$player\openxr_loader.dll" + '"')) }
    if ($ColorSpace) {
        $hashes['shaderSource'] = (Get-FileHash -LiteralPath "$assets\ProbeColor.shader").Hash
        $hashes['builderSource'] = (Get-FileHash -LiteralPath "$assets\Editor\BuildOpenXRProbe.cs").Hash
        $hashes['Probe_Data\globalgamemanagers'] = (Get-FileHash -LiteralPath "$player\Probe_Data\globalgamemanagers").Hash
        foreach ($file in Get-ChildItem -LiteralPath "$player\Probe_Data" -File -Filter '*.assets') {
            $hashes["Probe_Data\$($file.Name)"] = (Get-FileHash -LiteralPath $file.FullName).Hash
        }
        $report = [ordered]@{run=$run; evidence='controlled-unity-scripted-openxr-color'; space=$ColorSpace
            archiveSha256=$ArchiveSha256; binaries=$hashes; cases=@(); passed=$false; logs=[ordered]@{}}
        foreach ($name in 'editor.log','distribution.yaml') {
            $report.logs[$name] = (Get-FileHash -LiteralPath "$logs\$name").Hash
        }
        # Reuse the player within this color space. Each loader gets a fresh process.
        foreach ($offer in 28,29,91,87) {
            foreach ($name in $hashes.Keys) {
                if ($name -like '*Source') { continue }
                $path = if ($name -eq 'UnityVRInjector.dll') { $plugin } else { "$player\$name" }
                if ((Get-FileHash -LiteralPath $path).Hash -ne $hashes[$name]) { throw "Changed build input $name" }
            }
            $log = "$logs\player-$offer.log"
            $playerExit = Invoke-ProbeProcess "$player\Probe.exe" ($options + @('-ugevrColor',$ColorSpace,"$offer")) $log 90
            if (Test-Path -LiteralPath "$player\BepInEx\LogOutput.log") {
                Move-Item -LiteralPath "$player\BepInEx\LogOutput.log" -Destination "$logs\injector-$offer.log"
            }
            $case = & "$PSScriptRoot\Read-UnityOpenXRColor.ps1" -Log $log -ExitCode $playerExit -ColorSpace $ColorSpace -Offer $offer
            $report.cases += $case
            foreach ($name in "player-$offer.log","injector-$offer.log") {
                if (Test-Path -LiteralPath "$logs\$name") { $report.logs[$name] = (Get-FileHash -LiteralPath "$logs\$name").Hash }
            }
            $report.passed = $offer -eq 87 -and $case.passed
            $receipt = $report | ConvertTo-Json -Depth 5
            $receipt | Set-Content -Encoding UTF8 "$logs\result.json"
            if (!$case.passed) { $canRemove = $false; throw "Color $offer failed. $($case.failure) See $log" }
        }
        $receipt
        return
    }
    $playerExit = Invoke-ProbeProcess "$player\Probe.exe" $options $log 90
    if (Test-Path -LiteralPath "$player\BepInEx\LogOutput.log") {
        Copy-Item -LiteralPath "$player\BepInEx\LogOutput.log" -Destination $logs
    }
    if ($SessionLoss -or $LocalSpace) {
        if ($LocalSpace) {
            $report = & "$PSScriptRoot\Read-UnityOpenXRLocal.ps1" -Log $log -ExitCode $playerExit -Mode $LocalSpace
            if ($PoseClient) {
                try { $report.poseClient = & "$source\ReadPose.ps1" -Log $log }
                catch {
                    if ($report.passed) { $report.failure = $_.Exception.Message }
                    $report.passed = $false
                }
            }
        } else {
            $report = & "$PSScriptRoot\Read-UnityOpenXRLoss.ps1" -Log $log -ExitCode $playerExit
            $report.sessionLoss = $true
        }
        $report.logs = [ordered]@{}
        foreach ($name in 'editor.log','player.log','LogOutput.log','distribution.yaml') {
            if (Test-Path -LiteralPath "$logs\$name") {
                $report.logs[$name] = (Get-FileHash -LiteralPath "$logs\$name").Hash
            }
        }
    } else {
        $report = & "$PSScriptRoot\Read-UnityOpenXRProbe.ps1" -Log $log -ExitCode $playerExit -FocusCycle:$FocusCycle -SleepCycle:$SleepCycle -RestartCycle:$RestartCycle -ResizeCycle:$ResizeCycle -Injected:([bool]$InjectorArchive) -Jitter:([bool]$JitterProfile) -MatchedDepth:$MatchedDepth -ScaledDepth:$ScaledDepth
    }
    if ($ActionClient -or $EdgeOcclusion) {
        try {
            if ($JitterProfile) {
                $profileNumber = if ($JitterProfile -ceq 'Touch') { 1 } else { 2 }
                $report.jitter = & "$source\ReadWestConfirmHost.ps1" -Log $log -Profile $profileNumber
            } elseif ($LocalActionClient) {
                $report.localActions = & "$source\ReadLocalActions.ps1" -Log $log
            } elseif ($ActionClient) {
                $report.actions = & "$PSScriptRoot\Read-UnityOpenXRActions.ps1" -Log $log -BindingClient:$BindingClient
                if ($BindingClient) {
                    $report.bindings = & "$source\ReadBindings.ps1" -Log $log
                }
            } else {
                $report.edgeOcclusion = & "$PSScriptRoot\Read-UnityOpenXREdgeOcclusion.ps1" -Log $log -LastDisplayTime $report.lastDisplayTime
            }
        } catch {
            if ($report.passed) { $report.failure = $_.Exception.Message }
            $report.passed = $false
        }
    }
    if ($MatchedDepth) {
        try {
            $report.matchedDepth.editor = $editorIdentity
            $report.matchedDepth.player = Read-MatchedDepthUnityIdentity $log
            $report.matchedDepth.player.shader = Read-OpenXRDepthShader $log player
        } catch {
            if ($report.passed) { $report.failure = $_.Exception.Message }
            $report.passed = $false
        }
    }
    if ($ActionClient -or $EdgeOcclusion -or $MatchedDepth -or $SleepCycle) {
        $report.logs = [ordered]@{}
        $names = @('editor.log','player.log','LogOutput.log','distribution.yaml')
        if ($ActionClient -or $ScaledDepth -or $SleepCycle) {
            foreach ($phase in 'editor','player') {
                $names += @("$phase.log.intent.json","$phase.log.owned.json","$phase.log.outcome.json")
            }
        }
        foreach ($name in $names) {
            if (Test-Path -LiteralPath "$logs\$name") { $report.logs[$name] = (Get-FileHash -LiteralPath "$logs\$name").Hash }
            elseif (($ActionClient -or $ScaledDepth -or $SleepCycle) -and $report.passed) {
                $report.passed = $false
                $report.failure = "Missing probe evidence $name"
            }
        }
    }
    if ($InjectorArchive) { $report.archiveSha256 = $ArchiveSha256 }
    $report.run = $run
    $report.evidence = 'controlled-unity-scripted-openxr'
    $report.binaries = $hashes
    $receipt = $report | ConvertTo-Json -Depth 5
    $receipt | Set-Content -Encoding UTF8 "$logs\result.json"
    if (($SessionLoss -or $LocalSpace -or $EdgeOcclusion -or $MatchedDepth -or $ActionClient -or $SleepCycle) -and !$report.passed) { $canRemove = $false }
    if (!$report.passed) { throw "Probe failed. $($report.failure) See $log" }
    $receipt
} finally {
    if ($canRemove -and (Resolve-Path -LiteralPath $project).ProviderPath -eq $project -and
        (Split-Path $project -Parent) -eq (Join-Path $repo 'build')) {
        Remove-Item -LiteralPath $project -Recurse -Force
    }
}
