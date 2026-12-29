#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Archive,[string[]]$ForbiddenPath=@())
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$fixtureBase=[IO.Path]::GetFullPath((Join-Path $repo '.local-tools/distribution-checks'))
$fixture=Join-Path $fixtureBase ([guid]::NewGuid().ToString('N'))
$extracted=Join-Path $fixture 'extracted'
$null=New-Item -ItemType Directory -Force -Path $fixture
$success=$false
function Assert([bool]$value,[string]$message) { if(-not $value) { throw $message } }
function Manifest([string]$path) {
    $result=@{ files=[Collections.Generic.List[hashtable]]::new(); source_files=[Collections.Generic.List[hashtable]]::new()
        reference_files=[Collections.Generic.List[hashtable]]::new() }
    $section=''; $item=$null
    foreach($line in [IO.File]::ReadAllLines($path)) {
        if($line -match '^(source_files|reference_files|files):$') { $section=$Matches[1]; continue }
        if(-not $section -and $line -match '^([a-z_][a-z_0-9]*): (.+)$') {
            Assert (-not $result.ContainsKey($Matches[1])) 'Duplicate manifest header.'
            $result[$Matches[1]]=ConvertFrom-Json -InputObject $Matches[2] -NoEnumerate
        } elseif($section -and $line -match '^  - path: (.+)$') {
            $item=@{ path=ConvertFrom-Json -InputObject $Matches[1] -NoEnumerate }; $result[$section].Add($item)
        } elseif($section -and $item -and $line -match '^    sha256: (.+)$') {
            Assert (-not $item.ContainsKey('sha256')) 'Duplicate hash field.'
            $item.sha256=ConvertFrom-Json -InputObject $Matches[1] -NoEnumerate
        } else { throw 'Unsupported manifest syntax.' }
    }
    Assert ($result.schema_version -eq '1') 'Unsupported manifest version.'
    Assert ($result.source_revision -match '^[0-9a-f]{40}$' -and $result.source_dirty -is [bool]) 'Missing source provenance.'
    Assert ($result.physical_gameplay -eq 'unvalidated' -and $result.support_state -eq 'experimental') 'Package falsely advertises validation.'
    Assert ($result.manifest_self_hash -eq 'excluded' -and $result.game_payload -eq 'payload') 'Unexpected manifest/hash layout.'
    if ($result.ContainsKey('hash_algorithm')) {
        Assert ($result.hash_algorithm -ceq 'sha256' -and
            $result.support_controller_deployment -ceq 'controlled_fixture' -and
            $result.support_mono_d3d11_openvr -ceq 'named_build_simulated' -and
            $result.support_desktop_spectator -ceq 'offline_contract_only' -and
            $result.support_retail_il2cpp -ceq 'experimental_not_packaged' -and
            $result.support_physical_headset -ceq 'unverified') 'Unexpected capability support summary.'
        $openxr = if ($result.ContainsKey('openxr_d3d11_host')) { 'experimental_opt_in' } else { 'not_packaged' }
        Assert ($result.support_standalone_mono_d3d11_openxr -ceq $openxr) 'Unexpected standalone OpenXR support state.'
        Assert ($result.symbols -cin @('managed_portable_pdb','omitted')) 'Invalid symbol metadata.'
        Assert ($result.reference_files.path -ccontains 'UnityEngine.CoreModule.dll') 'Missing Unity core reference digest.'
    }
    foreach($section in @('files','source_files','reference_files')) {
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $previous = ''
        foreach($item in $result[$section]) {
            Assert ($item.path -is [string] -and $item.sha256 -match '^[0-9a-f]{64}$') 'Invalid manifest file entry.'
            Assert ($item.path -notmatch '(^|/)\.\.(/|$)' -and $item.path -notmatch '[:\\]' -and -not [IO.Path]::IsPathRooted($item.path)) 'Unsafe manifest path.'
            Assert ($seen.Add($item.path)) 'Duplicate manifest file.'
            if ($result.ContainsKey('hash_algorithm')) {
                Assert ([StringComparer]::Ordinal.Compare($previous, $item.path) -lt 0) 'Noncanonical manifest path order.'
                $previous = $item.path
            }
        }
    }
    return $result
}
function VerifyFiles([string]$root,$manifest) {
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($item in $manifest.files) {
        $path=Join-Path $root $item.path
        Assert (Test-Path -LiteralPath $path -PathType Leaf) ('Missing package file: '+$item.path)
        Assert ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $item.sha256) ('Hash mismatch: '+$item.path)
        $null=$seen.Add($item.path)
    }
    foreach($file in Get-ChildItem -LiteralPath $root -Recurse -File -Force) {
        $relative=[IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
        Assert ($relative -eq 'distribution.yaml' -or $seen.Contains($relative)) ('Unmanifested package file: '+$relative)
    }
}
function VerifySymbol([string]$binary, [string]$symbol) {
    $binaryStream = [IO.File]::OpenRead($binary)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($binaryStream)
        $pdbStream = [IO.File]::OpenRead($symbol)
        try {
            $pdb = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($pdbStream)
            try {
                $entries = @($pe.ReadDebugDirectory() | Where-Object { $_.IsPortableCodeView })
                Assert ($entries.Count -eq 1) 'Expected a portable PDB reference in the managed binary.'
                $codeView = $pe.ReadCodeViewDebugDirectoryData($entries[0])
                $id = [byte[]]@($pdb.GetMetadataReader([Reflection.Metadata.MetadataReaderOptions]::Default, $null).DebugMetadataHeader.Id)
                Assert ($id.Length -eq 20 -and $codeView.Guid -eq [guid]::new([byte[]]($id[0..15])) -and
                    $entries[0].Stamp -eq [BitConverter]::ToUInt32($id, 16) -and
                    [IO.Path]::GetFileName($codeView.Path) -ceq [IO.Path]::GetFileName($symbol)) 'Portable PDB does not match the shipped binary.'
            } finally { $pdb.Dispose() }
        } finally { $pdbStream.Dispose(); $pe.Dispose() }
    } finally { $binaryStream.Dispose() }
}
try {
    [IO.Compression.ZipFile]::ExtractToDirectory([IO.Path]::GetFullPath($Archive),$extracted)
    $manifest=Manifest (Join-Path $extracted 'distribution.yaml')
    VerifyFiles $extracted $manifest
    $symbols = @{
        'symbols/UGEVR.Controller.pdb' = 'controller/UGEVR.Controller.dll'
        'symbols/UGEVR.Frontend.pdb' = 'controller/UGEVR.Frontend.dll'
        'symbols/UnityVRInjector.pdb' = 'payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll'
    }
    $symbolFiles = @($manifest.files | Where-Object { $_.path -match '^symbols/|\.pdb$' })
    if ($manifest.symbols -ceq 'managed_portable_pdb') {
        Assert ($symbolFiles.Count -eq $symbols.Count) 'Missing or unexpected PDB files.'
        foreach ($item in $symbolFiles) {
            Assert ($symbols.Keys -ccontains $item.path) 'Unexpected PDB location.'
            VerifySymbol (Join-Path $extracted $symbols[$item.path]) (Join-Path $extracted $item.path)
        }
    } else { Assert ($symbolFiles.Count -eq 0) 'Undeclared PDB files.' }
    $files=@(Get-ChildItem -LiteralPath $extracted -Recurse -File -Force)
    foreach($file in $files) {
        $relative=[IO.Path]::GetRelativePath($extracted,$file.FullName).Replace('\','/')
        Assert ($relative -notmatch '(^|/)(Managed|evidence|research|\.local-tools|frame-testbench|bin|obj)(/|$)' -and $relative -notmatch '\.(assets|unity|log|bmp|png|jpg|mp4)$' -and $file.Name -notmatch '^UnityEngine.*\.dll$') ('Forbidden package content: '+$relative)
        # Read both encodings to detect private build/reference paths in binaries.
        $bytes=[IO.File]::ReadAllBytes($file.FullName)
        $ascii=[Text.Encoding]::UTF8.GetString($bytes); $unicode=[Text.Encoding]::Unicode.GetString($bytes)
        foreach($private in @($repo,$env:USERPROFILE)+$ForbiddenPath) {
            if(-not $private) { continue }
            foreach($variant in @($private,$private.Replace('\','/'),$private.Replace('\','\\'))) {
                Assert (-not $ascii.Contains($variant,[StringComparison]::OrdinalIgnoreCase) -and -not $unicode.Contains($variant,[StringComparison]::OrdinalIgnoreCase)) ('Private path in package file: '+$relative)
            }
        }
    }
    Assert (@($files | Where-Object Name -eq 'UnityVRInjector.dll').Count -eq 1) 'Distribution must contain one managed injector.'
    Assert (@($files | Where-Object Name -eq 'UnityVRRenderBridge.dll').Count -eq 1) 'Distribution must contain one native bridge.'
    $hosts = @($files | Where-Object Name -eq 'UGEVR.OpenXR.dll')
    Assert (@($files | Where-Object Name -eq 'openxr_loader.dll').Count -eq 0) 'Unexpected OpenXR loader.'
    if ($manifest.ContainsKey('openxr_d3d11_host')) {
        $relative = $manifest.openxr_d3d11_host
        Assert ($relative -cin @('experimental/openxr-d3d11/UGEVR.OpenXR.dll','payload/UGEVR.OpenXR.dll')) 'Unexpected OpenXR host location.'
        Assert ($hosts.Count -eq 1 -and
            $hosts[0].FullName -eq (Join-Path $extracted $relative)) 'OpenXR host must match its declared location.'
        foreach ($name in 'LICENSE','openxr.h','openxr_platform.h','openxr_platform_defines.h') {
            $source = @($manifest.source_files | Where-Object path -ceq "vendor/openxr/$name")
            Assert ($source.Count -eq 1 -and $source[0].sha256 -eq
                (Get-FileHash -LiteralPath (Join-Path $extracted "vendor/openxr/$name")).Hash) 'OpenXR source or license mismatch.'
        }
    } else { Assert ($hosts.Count -eq 0) 'Undeclared OpenXR host.' }
    $config=Join-Path $extracted 'payload/BepInEx/config/BepInEx.cfg'
    if($manifest.ContainsKey('bepinex_disk_log_disabled')) {
        Assert ($manifest.bepinex_disk_log_disabled -is [bool]) 'Invalid BepInEx disk logging flag.'
        $expectedHash=if($manifest.bepinex_disk_log_disabled) {
            '569d3594bb9bda402e6f0ff6a936cf8bdc24640cee040d0502c5af7170be0b50'
        } else {
            '3242f51c5393320a62629921512da863e47bfd837528b635c253f390c9a01c96'
        }
        Assert ((Get-FileHash -LiteralPath $config).Hash -eq $expectedHash) 'Loader configuration differs from the declared package settings.'
    } else {
        Assert ([IO.File]::ReadAllText($config) -ceq "[Chainloader]`nHideManagerGameObject = true`n") 'Invalid legacy loader configuration.'
    }
    foreach($required in @('controller/UGEVR.Frontend.exe','controller/UGEVR.Frontend.dll','controller/UGEVR.Frontend.runtimeconfig.json','controller/UGEVR.Frontend.deps.json','controller/UGEVR.Controller.exe','controller/UGEVR.Controller.dll','controller/UGEVR.Controller.runtimeconfig.json','controller/UGEVR.Controller.deps.json','scripts/Deploy-Session.ps1','scripts/Deployment-Receipt.ps1','scripts/Manage-Installation.ps1','scripts/UGEVR.ps1','payload/winhttp.dll','payload/.doorstop_version','vendor/BepInEx-LICENSE','vendor/Valve-OpenVR-LICENSE','vendor/DotNetHost-LICENSE.txt','vendor/DotNetHost-ThirdPartyNotices.txt')) { Assert (Test-Path -LiteralPath (Join-Path $extracted $required)) ('Required package file missing: '+$required) }
    $runtime=Get-Content -Raw -LiteralPath (Join-Path $extracted 'controller/UGEVR.Controller.runtimeconfig.json') | ConvertFrom-Json
    Assert ($runtime.runtimeOptions.framework.name -eq 'Microsoft.NETCore.App' -and $runtime.runtimeOptions.framework.version -match '^10\.') 'Unexpected controller runtime requirement.'
    $help=& (Join-Path $extracted 'controller/UGEVR.Controller.exe') help
    Assert ($LASTEXITCODE -eq 0 -and ($help -join "`n") -match 'UGEVR launch') 'Extracted apphost help failed.'

    $wrapperHelp=& (Join-Path $extracted 'scripts/UGEVR.ps1') help
    Assert ($LASTEXITCODE -eq 0 -and ($wrapperHelp -join "
") -match 'UGEVR launch') 'Extracted PowerShell wrapper help failed.'
    $deploy=Join-Path $extracted 'scripts/Deploy-Session.ps1'
    $game=Join-Path $fixture 'game'; $session=Join-Path $fixture 'session'
    $null=New-Item -ItemType Directory -Path $game
    [IO.File]::WriteAllText((Join-Path $game 'save.fixture'),'preserved')
    $null=& $deploy -Operation Deploy -GameRoot $game -DistributionRoot (Join-Path $extracted 'payload') -SessionDirectory $session
    foreach($payloadFile in Get-ChildItem -LiteralPath (Join-Path $extracted 'payload') -Recurse -File -Force) {
        $relative=[IO.Path]::GetRelativePath((Join-Path $extracted 'payload'),$payloadFile.FullName)
        Assert ((Get-FileHash -LiteralPath (Join-Path $game $relative)).Hash -eq (Get-FileHash -LiteralPath $payloadFile.FullName).Hash) 'Payload deployment bytes differ.'
    }
    Assert (-not (Test-Path -LiteralPath (Join-Path $game 'controller'))) 'Controller was deployed into the game.'
    $null=& $deploy -Operation Restore -GameRoot $game -SessionDirectory $session
    Assert (@(Get-ChildItem -LiteralPath $game -Force).Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $game 'save.fixture')) -eq 'preserved') 'Extracted deployment did not restore the fixture.'

    & (Join-Path $repo 'tests/Test-DesktopConsole.ps1') -ControllerDirectory (Join-Path $extracted 'controller')
    $frontend=Join-Path $extracted 'controller/UGEVR.Frontend.Cli.exe'
    $frontendRuntime=Get-Content -Raw -LiteralPath (Join-Path $extracted 'controller/UGEVR.Frontend.runtimeconfig.json') | ConvertFrom-Json
    Assert ($frontendRuntime.runtimeOptions.frameworks.name -contains 'Microsoft.WindowsDesktop.App') 'The packaged frontend must include the desktop library.'
    & dotnet run --project (Join-Path $repo 'tests/DesktopLaunchVerification') -c Release -- (Join-Path $extracted 'controller')
    Assert ($LASTEXITCODE -eq 0) 'The desktop launcher refused its own package.'
    & (Join-Path $repo 'tests/Test-DesktopLaunchLifecycle.ps1') -PackageRoot $extracted
    & (Join-Path $repo 'tests/Test-Frontend.ps1') -FrontendPath $frontend
    & (Join-Path $repo 'tests/Test-FrontendPreferences.ps1') -FrontendPath $frontend
    & (Join-Path $repo 'tests/Test-FrontendSelection.ps1') -FrontendPath $frontend
    & (Join-Path $repo 'tests/Test-SessionSelection.ps1') -ControllerPath (Join-Path $extracted 'controller/UGEVR.Controller.dll')
    $manager=Join-Path $extracted 'scripts/Manage-Installation.ps1'
    $player=Join-Path $fixture 'mono-player'
    & python -B (Join-Path $repo 'tests/create_install_player.py') $player
    Assert ($LASTEXITCODE -eq 0) 'Failed to create the offline Mono player fixture.'
    $install=@{GameExecutable=(Join-Path $player 'Example.exe'); InstallDirectory=(Join-Path $fixture 'installation')}
    [IO.File]::WriteAllText((Join-Path $player 'save.fixture'),'preserved')
    $installed=& $manager -Operation Install @install -DistributionRoot (Join-Path $extracted 'payload')
    Assert ($installed.state -eq 'active' -and !$installed.changed_files.Count) 'Packaged installation failed.'
    $removed=& $manager -Operation Remove @install
    Assert ($removed.state -eq 'removed' -and @(Get-ChildItem -LiteralPath $player -Force).Count -eq 4 -and
        [IO.File]::ReadAllText((Join-Path $player 'save.fixture')) -eq 'preserved') 'Packaged removal failed.'
    # Check hash rejection through the same reader after a controlled mutation.
    $tampered=Join-Path $extracted 'README.txt'; $original=[IO.File]::ReadAllBytes($tampered)
    [IO.File]::AppendAllText($tampered,"`ncontrolled mutation")
    $rejected=$false; try { VerifyFiles $extracted $manifest } catch { $rejected=$true }
    Assert $rejected 'Tampered package was accepted.'
    [IO.File]::WriteAllBytes($tampered,$original); VerifyFiles $extracted $manifest

    # This source-side fixture is not shipped; the extracted runtime operations
    # receive only their packaged DLL/script paths and controlled child identity.
    $checksProject=Join-Path $repo 'controller/checks/UGEVR.Controller.Checks/UGEVR.Controller.Checks.csproj'
    $checksOutput=Join-Path $fixture 'controller-checks'
    & dotnet build $checksProject -c Release --output $checksOutput
    Assert ($LASTEXITCODE -eq 0) 'Could not build the source-side controller fixtures.'
    $checks=Join-Path $checksOutput 'UGEVR.Controller.Checks.exe'
    $controller=Join-Path $extracted 'controller/UGEVR.Controller.dll'
    & $checks $controller $deploy
    Assert ($LASTEXITCODE -eq 0) 'Extracted controller public CLI fixture checks failed.'
    & $checks $controller --provider-only
    Assert ($LASTEXITCODE -eq 0) 'Extracted controller cooperative provider checks failed.'
    & $checks $controller --callbacks-only
    Assert ($LASTEXITCODE -eq 0) 'Extracted controller callback checks failed.'
    $success=$true
    Write-Output ('PASS development distribution: '+$manifest.files.Count+' hashes, omissions/private paths, apphost/.NET10 metadata, payload deployment/restoration, tamper rejection and extracted controller fixture CLI.')
    Write-Output ('Archive SHA256: '+(Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash.ToLowerInvariant())
} finally {
    if($success) {
        $resolved=[IO.Path]::GetFullPath($fixture)
        if(-not $resolved.StartsWith($fixtureBase+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe packaging fixture cleanup path.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    } else { Write-Output ('Retained failed packaging fixture for inspection: '+$fixture) }
}
