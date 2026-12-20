param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion, [switch]$FeedbackOnly, [switch]$ConfirmOnly)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
[void]$PSBoundParameters.Remove("FeedbackOnly")
[void]$PSBoundParameters.Remove("ConfirmOnly")
if ($ConfirmOnly -and $FeedbackOnly) { throw 'Select only one managed contract' }
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$hostDir = Join-Path $root.FullName 'host'
$loaderDir = Join-Path $root.FullName 'probe'
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB

function Test-LocalObserverBuild {
    # These are metadata references only. Never start Unity or load the injector here.
    $unity = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine'
    $core = "$repo\vendor\BepInEx\BepInEx\core"
    $pins = @{
        'BepInEx.dll' = '8255b28902886085c578b9e427d3073c97002db85176d2090cdeda90ef14ce70'
        '0Harmony.dll' = '1a21cc03424fc82c3dd1346905d16494536b9595ae4162228d99fb7c285c1031'
    }
    foreach ($name in $pins.Keys) {
        if ((Get-FileHash -LiteralPath "$core\$name").Hash -ne $pins[$name]) {
            throw "Expected pinned BepInEx 5.4.23.5 x64 reference $name"
        }
    }
    $private = New-Item -ItemType Directory -Path (Join-Path $root.FullName 'observer')
    try {
        & dotnet build "$repo\src\UnityVRInjector.csproj" -c Release -v:q -p:NuGetAudit=false `
            "-p:GameManaged=$unity" "-p:MSBuildProjectExtensionsPath=$private/obj/" `
            "-p:IntermediateOutputPath=$private/obj/" -o "$private\bin"
        if ($LASTEXITCODE) { throw 'Private managed injector compilation failed' }
        & "$repo\diagnostics\UnityOpenXR\BuildLocalActionObserver.ps1" -Injector "$private\bin\UnityVRInjector.dll" `
            -Core "$core\BepInEx.dll" -Output "$private\LocalActionObserver.dll" -UnityManaged $unity
        if (!(Test-Path -LiteralPath "$private\LocalActionObserver.dll" -PathType Leaf)) { throw 'Missing local observer' }
        & "$repo\diagnostics\UnityOpenXR\BuildLocalActionObserver.ps1" -Injector "$private\bin\UnityVRInjector.dll" `
            -Core "$core\BepInEx.dll" -Output "$private\WestConfirmObserver.dll" -UnityManaged $unity -Jitter
        if (!(Test-Path -LiteralPath "$private\WestConfirmObserver.dll" -PathType Leaf)) { throw 'Missing jitter observer' }
        Write-Output 'PASS independent local component compile against the managed injector and Unity references'
    } finally {
        if ($private.Parent.FullName -ne $root.FullName -or $private.Name -ne 'observer') { throw 'Unexpected observer output path' }
        Remove-Item -LiteralPath $private.FullName -Recurse -Force
    }
}

function Test-LocalActionTrace([string[]]$Lines) {
    $reader = "$repo\diagnostics\UnityOpenXR\ReadLocalActions.ps1"
    $markers = @($Lines | Where-Object { $_ -match 'LOCAL_ACTION|OPENXR_ACTION' })
    $Lines | Set-Content trace.log
    & $reader -Log trace.log
    $unity = @($markers | ForEach-Object { $_ + ' ' })
    $unity | Set-Content trace.log
    & $reader -Log trace.log | Out-Null
    function Assert-LocalRefusal([string[]]$Changed) {
        $Changed | Set-Content trace.log -Encoding UTF8
        try { & $reader -Log trace.log | Out-Null } catch {
            if ($_.Exception.Message -match '^(Unexpected local action marker|Incomplete or extra local action trace)') { return }
            throw
        }
        throw 'Accepted altered local action trace'
    }
    Assert-LocalRefusal $markers[1..13]
    Assert-LocalRefusal ($markers + $markers[7])
    Assert-LocalRefusal ($markers + 'OPENXR_ACTION add recipient=1 generation=1')
    $bad = $markers.Clone()
    $bad[7],$bad[8] = $bad[8],$bad[7]
    Assert-LocalRefusal $bad
    $bad = $unity.Clone()
    $bad[4] = $markers[4]
    Assert-LocalRefusal $bad
    Assert-LocalRefusal ($unity | ForEach-Object { $_ + ' ' })
    Assert-LocalRefusal ($markers | ForEach-Object { $_ + "`t" })
    foreach ($value in 'generation=2','peer=0','eyes=2','before=1','after=1','releases=0','trigger=0.75','frame=5','spaces=4') {
        Assert-LocalRefusal ($markers.Replace($value,'invalid'))
    }
    Assert-LocalRefusal ($markers.Replace('Cancelled','Sample'))
    Assert-LocalRefusal ($markers.Replace('peer=0','peer=1'))
    Assert-LocalRefusal ($markers.Replace('Cancelled','cancelled'))
    Write-Output 'PASS local component stereo, isolation, cancellation and receipt controls'
}

function Test-ActionProcess {
    # Exercise the production function without running the Unity staging script.
    $tokens = $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile(
        "$PSScriptRoot\Test-UnityOpenXRProbe.ps1", [ref]$tokens, [ref]$errors)
    # Only evaluate the parameter guards, never the archive or launch code.
    $guardEnd = $ast.EndBlock.Statements | Where-Object { $_.Extent.Text.StartsWith('if ($InjectorArchive -or $ArchiveSha256)') }
    if (!$guardEnd) { throw 'Missing archive guard' }
    $guards = [scriptblock]::Create($ast.Extent.Text.Substring(0,$guardEnd.Extent.StartOffset) + 'return ([bool]$ActionClient -or [bool]$SleepCycle)')
    foreach ($mode in 'LocalActionClient','BindingClient','SleepCycle') {
        $opt = @{ RunPlayer=$true; InjectorArchive='fixture'; ArchiveSha256='fixture' }
        $opt[$mode] = $true
        if (!(& $guards @opt)) { throw 'Missing scripted action custody' }
        foreach ($key in 'ActionClient','LocalActionClient','BindingClient','MatchedDepth','SleepCycle','ScaledDepth','SessionLoss','FocusCycle','ResizeCycle','RestartCycle',
            'EdgeOcclusion','PoseClient','ColorSpace','LocalSpace','RunPlayer','InjectorArchive','ArchiveSha256') {
            if ($key -eq $mode) { continue }
            $mixed = $opt.Clone()
            if ($opt.ContainsKey($key)) { $mixed.Remove($key) }
            elseif ($key -eq 'ColorSpace') { $mixed[$key] = 'Linear' }
            elseif ($key -eq 'LocalSpace') { $mixed[$key] = 'change' }
            else { $mixed[$key] = $true }
            try { & $guards @mixed | Out-Null } catch {
                if ($_.Exception.Message -match '^(Choose either|Matched depth requires|Use ActionClient only|SleepCycle requires)') { continue }
                throw
            }
            throw "Accepted $mode with altered $key"
        }
    }
    foreach ($name in 'Get-ActionStartUtc','Invoke-ProbeProcess') {
        $fn = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
            $n.Name -eq $name }, $false)
        if ($errors -or !$fn) { throw "Missing probe function $name" }
        . ([scriptblock]::Create($fn.Extent.Text))
    }
    $ActionClient = $true
    $run = $root.Name
    $project = $root.FullName
    $player = (New-Item -ItemType Directory "$project\synthetic player").FullName
    $exe = "$player\Probe.exe"
    @'
using System;
using System.IO;
using System.Threading;
class SyntheticChild {
    static int Main(string[] args) {
        string log = args[3];
        if (args[2] != "-logFile" || !File.Exists(log + ".intent.json")) return 101;
        if (args[0] == "fault") {
            Thread.Sleep(600);
            if (!File.Exists(log + ".failure.json")) return 103;
        } else if (args[0] != "exit") {
            using (var gate = EventWaitHandle.OpenExisting(args[0]))
                if (!gate.WaitOne(15000)) return 102;
        }
        File.WriteAllText(log, "natural exit");
        return int.Parse(args[1]);
    }
}
'@ | Set-Content "$player\Child.cs" -Encoding ASCII
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" "$player\Child.cs"
    if ($LASTEXITCODE) { throw 'Synthetic child compilation failed' }
    $editor = "$player\Editor.exe"
    Copy-Item $exe $editor
    foreach ($code in 0,17) {
        $script:canRemove = $true
        $log = "$player\normal-$code.log"
        $result = Invoke-ProbeProcess $exe @('exit',"$code") $log 10
        $receipt = Get-Content "$log.outcome.json" -Raw | ConvertFrom-Json
        if ($result -isnot [int] -or $result -ne $code -or $receipt.exitCode -ne $code -or
            $receipt.status -ne 'exited' -or $script:canRemove -ne ($code -eq 0)) { throw 'Wrong numeric exit' }
    }
    $logs = (New-Item -ItemType Directory "$project\logs").FullName
    $script:canRemove = $true
    [void](Invoke-ProbeProcess $editor @('exit','0') "$logs\editor.log" 10)
    [void](Invoke-ProbeProcess $exe @('exit','0') "$logs\player.log" 10)
    'fixture' | Set-Content "$logs\LogOutput.log","$logs\distribution.yaml"
    $pin = $ast.Find({ param($n) $n -is [Management.Automation.Language.IfStatementAst] -and
        $n.Extent.Text.StartsWith('if ($ActionClient -or $EdgeOcclusion -or $MatchedDepth -or $SleepCycle)') }, $false)
    $pinEvidence = [scriptblock]::Create($pin.Extent.Text)
    $report = @{ passed = $true }
    . $pinEvidence
    if (!$report.passed -or $report.logs.Count -ne 10) { throw 'Incomplete action evidence' }
    $ActionClient = $false
    $SleepCycle = $true
    $report = @{ passed = $true }
    . $pinEvidence
    if (!$report.passed -or $report.logs.Count -ne 10) { throw 'Incomplete sleep evidence' }
    Remove-Item -LiteralPath "$logs\player.log.owned.json"
    . $pinEvidence
    if ($report.passed -or $report.failure -notlike '*player.log.owned.json') { throw 'Accepted missing ownership' }
    $ActionClient = $true
    $SleepCycle = $false
    $report = @{ passed = $true }
    . $pinEvidence
    if ($report.passed -or $report.failure -notlike '*player.log.owned.json') { throw 'Accepted missing action ownership' }
    foreach ($phase in 'editor','player','sleep') {
        $SleepCycle = $phase -eq 'sleep'
        $ActionClient = !$SleepCycle
        $gateName = [guid]::NewGuid().ToString('N')
        $gate = [Threading.EventWaitHandle]::new($false, 'ManualReset', $gateName)
        $log = "$player\$phase.log"
        $file = if ($phase -eq 'editor') { $editor } else { $exe }
        $script:canRemove = $true
        $child = $null
        try {
            try {
                Invoke-ProbeProcess $file @($gateName,'23') $log 0
                throw 'Continued after timeout'
            } catch {
                if ($_.Exception.Message -notlike 'Action probe timed out.*') { throw }
            }
            try {
                Invoke-ProbeProcess $exe @('exit','0') "$log.later" 10
                throw 'Launched after timeout'
            } catch {
                if ($_.Exception.Message -notlike 'Previous action process unresolved*') { throw }
            }
            $owned = Get-Content "$log.owned.json" -Raw | ConvertFrom-Json
            $timeout = Get-Content "$log.outcome.json" -Raw | ConvertFrom-Json
            $child = [Diagnostics.Process]::GetProcessById($owned.pid)
            # Retain a query handle before releasing the synthetic child's gate.
            [void]$child.Handle
            if ($script:canRemove -or $timeout.status -ne 'timeout' -or $timeout.pid -ne $owned.pid -or
                $owned.path -ne $child.MainModule.FileName -or $owned.path -ne $file -or
                $owned.startUtc -ne $child.StartTime.ToUniversalTime().ToString('o') -or
                $owned.project -ne $project -or $owned.log -ne $log -or $owned.run -ne $run -or
                (Test-Path "$log.later.intent.json")) { throw 'Timeout lost ownership or continued' }
            [void]$gate.Set()
            if (!$child.WaitForExit(10000) -or $child.ExitCode -ne 23 -or
                (Get-Content $log -Raw) -ne 'natural exit') { throw "Wrong natural exit for $phase ($($child.ExitCode))" }
        } finally {
            [void]$gate.Set()
            if ($child) { $child.Dispose() }
            $gate.Dispose()
        }
    }
    $ActionClient = $true
    $SleepCycle = $false
    foreach ($fault in 'write','identity') {
        $script:canRemove = $true
        $log = "$logs\$fault.log"
        if ($fault -eq 'write') {
            'preexisting' | Set-Content "$log.owned.json"
        } else {
            function Get-ActionStartUtc($child) {
                if ($child.HasExited) { throw 'Child already exited' }
                throw 'Synthetic start time failure'
            }
        }
        try {
            Invoke-ProbeProcess $exe @('fault','29') $log 0
            throw 'Accepted failed ownership'
        } catch {
            if ($_.Exception.Message -notlike 'Action ownership failed*') { throw }
        }
        $failure = Get-Content "$log.failure.json" -Raw | ConvertFrom-Json
        if ($script:canRemove -or $failure.status -ne 'ownership-failed' -or !$failure.pid -or
            ($fault -eq 'identity' -and $failure.failure -ne 'Synthetic start time failure') -or
            ($fault -eq 'write' -and (!$failure.startUtc -or (Get-Content "$log.owned.json") -ne 'preexisting')) -or
            (Test-Path "$log.outcome.json") -or (Get-Content $log -Raw) -ne 'natural exit') {
            throw "Lost process custody on $fault failure"
        }
    }
    Write-Output 'PASS live identity and ownership-write failures retained through natural exit'
    Write-Output 'PASS passive editor/player timeouts, owned natural exits and numeric results'
}

function Assert-FeedbackCoverage([string[]]$Lines) {
    foreach ($expected in 'PASS selected software hands, clamp, expiry, refusal and cancellation',
        'PASS bounded cooperative host, assigned software hands, expiry and output loss',
        'PASS addressed feedback, slot reuse, independent channels and deadlines') {
        if (@($Lines -ceq $expected).Count -ne 1) { throw "Missing or duplicate feedback check $expected" }
    }
}

function Build-ActionContract([string]$Entry) {
    $managed='OpenVrLegacyPairReader','OpenVrGamepadDiagnostic','OpenVrDualGamepadDiagnostic','OpenXRGameplay',
        'OpenXRD3D11Host','OpenXRD3D11Handoff','OpenXRActionRoute','OpenXRLocalDelivery',
        'OpenXRLocalInput','OpenXRLocalFeedback','OpenXRActionSelection','Injector.OpenXRActions' | ForEach-Object { "$repo\src\$_.cs" }
    $managed += "$repo\tests\OpenXRLocalPlayerContract.cs"
    $managed += "$repo\tests\OpenXRLocalConfirmContract.cs"
    $managed += "$repo\diagnostics\UnityOpenXR\LocalActionObserver.cs"
    $managed += "$repo\diagnostics\UnityOpenXR\WestConfirmObserver.cs"
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /warnaserror /unsafe /platform:x64 /main:$Entry /out:Contract.exe @managed "$repo\vendor\openvr_api.cs" "$repo\tests\OpenXRGameplayContract.cs" "$repo\tests\OpenXRActionHostContract.cs"
    if ($LASTEXITCODE) { throw 'Managed contract compilation failed' }
}

try {
    if (!$FeedbackOnly) {
        $confirmDir = New-Item -ItemType Directory -Path (Join-Path $root.FullName 'confirm')
        Push-Location $confirmDir.FullName
        try {
            Build-ActionContract 'LocalConfirmContract'
            & .\Contract.exe
            if ($LASTEXITCODE) { throw 'Managed confirm mapping failed' }
        } finally { Pop-Location }
        if ($ConfirmOnly) { return }
    }
    if ($FeedbackOnly) {
        [void](New-Item -ItemType Directory -Path $hostDir)
        Push-Location $hostDir
        try {
            Build-ActionContract 'LocalPlayerContract'
            $feedbackLines = @(& .\Contract.exe)
            if ($LASTEXITCODE) { throw 'Managed software feedback contract failed' }
            Assert-FeedbackCoverage $feedbackLines
            $feedbackLines
        } finally { Pop-Location }
        return
    }
    $tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
    Test-LocalObserverBuild
    Test-ActionProcess
    & (Join-Path $PSScriptRoot 'Build-OpenXRD3D11Host.ps1') -IncludeActions -IncludePoseSdk -Tools $tools -OutputDirectory $hostDir
    & (Join-Path $PSScriptRoot 'Build-OpenXRProbeLoader.ps1') -ActionClient -OutputDirectory $loaderDir @PSBoundParameters
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    Push-Location $hostDir
    try {
        Copy-Item "$loaderDir/openxr_loader.dll" .
        & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeActionDevice.dll d3d11.lib "$repo\tests\native\OpenXRActionDevice.cpp"
        if ($LASTEXITCODE) { throw 'Device fixture compilation failed' }
        Build-ActionContract 'ActionHostContract'
        $oracle = "$PSScriptRoot\Read-UnityOpenXRActions.ps1"
        $lines = @(& .\Contract.exe)
        if ($LASTEXITCODE) { throw 'Scripted host failed' }
        $lines | Set-Content trace.log
        & $oracle -Log trace.log
        $private = New-Item -ItemType Directory -Path (Join-Path $root.FullName 'selection')
        try {
            & dotnet build "$repo/controller/UGEVR.Controller" -c Release -p:NuGetAudit=false -o "$private/controller" -v:q
            if ($LASTEXITCODE) { throw 'Private controller build failed' }
            $selection = & "$repo/diagnostics/UnityOpenXR/SelectBindings.ps1" -Controller "$private/controller/UGEVR.Controller.dll" -Stage "$private/test"
        } finally {
            if ($private.Parent.FullName -ne $root.FullName -or $private.Name -ne 'selection') { throw 'Unexpected selection stage' }
            Remove-Item -LiteralPath $private.FullName -Recurse -Force
        }
        & .\Contract.exe wrong-game -ugevrPairedActions ($selection.Replace('1001','1002'))
        if ($LASTEXITCODE) { throw 'Expected rejection for a different player' }
        $bound = @(& .\Contract.exe bindings -ugevrPairedActions $selection)
        if ($LASTEXITCODE) { throw 'Custom binding suggestions failed' }
        $bound | Set-Content bindings.log
        & $oracle -Log bindings.log -BindingClient
        foreach ($custom in $true,$false) {
            $wrong = if ($custom) { 'trace.log' } else { 'bindings.log' }
            try { & $oracle -Log $wrong -BindingClient:$custom | Out-Null }
            catch { if ($_.Exception.Message -eq 'Wrong recording binding mode') { continue }; throw }
            throw 'Accepted a recording from the other mode'
        }
        $reader = "$repo/diagnostics/UnityOpenXR/ReadBindings.ps1"
        & $reader -Log bindings.log
        $markers = @($bound | Where-Object { $_ -cmatch '^OPENXR_BINDING ' } | ForEach-Object { $_ + ' ' })
        $markers | Set-Content bindings.log
        & $reader -Log bindings.log | Out-Null
        function Assert-RejectedBinding([string[]]$trace) {
            $trace | Set-Content bindings.log
            try { & $reader -Log bindings.log | Out-Null }
            catch { if ($_.Exception.Message -match '^(Unexpected binding marker|Missing or extra binding markers)') { return }; throw }
            throw 'Accepted incorrect binding evidence'
        }
        Assert-RejectedBinding $lines
        Assert-RejectedBinding $markers[0..23]
        Assert-RejectedBinding ($markers + $markers[0])
        foreach ($key in '1001','touch=5','index=10','y/click','b/click','squeeze/value','left/input') {
            Assert-RejectedBinding ($markers.Replace($key,'changed'))
        }
        & .\Contract.exe revoke-bindings -ugevrPairedActions $selection | Out-Null
        if ($LASTEXITCODE) { throw 'Held binding revocation failed' }
        Write-Output 'PASS game-bound action suggestions and sticky cancellation'
        $unity = @($lines | Where-Object { $_ -cmatch '^OPENXR_ACTION ' } | ForEach-Object { $_ + ' ' })
        $unity | Set-Content trace.log
        & $oracle -Log trace.log | Out-Null
        function Assert-RejectedTrace([string[]]$trace) {
            $trace | Set-Content trace.log -Encoding UTF8
            try { & $oracle -Log trace.log | Out-Null } catch {
                if ($_.Exception.Message -match '^(Unexpected action event|Incomplete or extra action trace)') { return }
                throw
            }
            throw 'Accepted altered action trace'
        }
        foreach ($suffix in '', '  ', "`t", [string][char]0xA0, ' extra') {
            $bad = $unity.Clone()
            $bad[7] = $bad[7].TrimEnd() + $suffix
            Assert-RejectedTrace $bad
        }
        Assert-RejectedTrace ($unity | ForEach-Object { $_ + ' ' })
        Assert-RejectedTrace ($unity | ForEach-Object { ' ' + $_ })
        Assert-RejectedTrace ($unity + 'OPENXR_ACTION')
        Assert-RejectedTrace $unity[1..17]
        $reordered = $unity.Clone()
        $reordered[2], $reordered[3] = $reordered[3], $reordered[2]
        Assert-RejectedTrace $reordered
        foreach ($mutation in 'recipient=1 move','sample=5','poses=1,2,3,4','cancel','epoch=1','spaces=4') {
            Assert-RejectedTrace ($lines.Replace($mutation,'invalid'))
            Assert-RejectedTrace ($unity.Replace($mutation,'invalid'))
        }
        & .\Contract.exe sync | Out-Null
        if ($LASTEXITCODE) { throw 'Sync failure did not drain safely' }
        & .\Contract.exe fault | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to surface action destruction failure' }
        foreach ($mode in 'local','disable','pad','dpad','switch','return','refuse-switch',
            'menu-held','menu-pending','menu-read','menu-resume','menu-fresh','menu-switch','refuse-menu') {
            $localLines = @(& .\Contract.exe $mode -ugevrPairedActions)
            if ($LASTEXITCODE) { throw "Local action admission, isolation or cancellation failed in $mode" }
            if ($mode -eq 'pad') { Assert-FeedbackCoverage $localLines }
            $localLines
        }
        $component = @(& .\Contract.exe component -ugevrPairedActions)
        if ($LASTEXITCODE) { throw 'Local component delivery failed' }
        Test-LocalActionTrace $component
        foreach ($profile in 1,2) {
            $mode = if ($profile -eq 1) { 'touch-jitter' } else { 'index-jitter' }
            & .\Contract.exe $mode -ugevrPairedActions > "$mode.log"
            if ($LASTEXITCODE) { throw "West/Confirm host failed in $mode" }
            $check = "$repo/diagnostics/UnityOpenXR/ReadWestConfirmHost.ps1"
            & $check -Log "$mode.log" -Profile $profile
            $trace = Get-Content "$mode.log"
            $trace
            foreach ($mutation in @('epoch=1','frame=23 time=244444442','pair=16 generation=2','eyes=2','peer=0','poses=92')) {
                $trace.Replace($mutation,'invalid') | Set-Content bad-jitter.log
                try { & $check -Log bad-jitter.log -Profile $profile | Out-Null }
                catch { if ($_.Exception.Message -like 'Wrong West/Confirm host row*') { continue }; throw }
                throw "Accepted altered West/Confirm host $mutation"
            }
        }
    } finally { Pop-Location }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    foreach ($dir in $root.GetDirectories()) {
        foreach ($file in $dir.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
        Remove-Item -LiteralPath $dir.FullName
    }
    Remove-Item -LiteralPath $root.FullName
}
