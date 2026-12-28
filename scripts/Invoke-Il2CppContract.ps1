# The session test expects DLLs in this order, then 2021 mocks, then 6000 mocks.
param(
    [string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion,
    [Parameter(Mandatory)] [string]$Name,
    [ValidateSet('Bridge','Abi','Client','Session')] [string]$Mode = 'Bridge',
    [string]$Mock, [string[]]$Sources, [switch]$PassMockPaths
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
. "$PSScriptRoot\Il2CppModules.ps1"
$abi = Get-Il2CppModules

function Build-ContractBinary([string]$File, [string[]]$Inputs, [string[]]$Flags = @()) {
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    if ($File.EndsWith('.dll')) { $options += '/LD' }
    & $tools.Compiler @options @Flags "/Fe$File" @Inputs
    if ($LASTEXITCODE) { throw "$File compilation failed." }
}

function Build-MockPair([string]$Stem, [string]$Source) {
    $inputFile = "$repo\tests\native\MockIl2Cpp$($Source)Dll.cpp"
    Build-ContractBinary "MockIl2Cpp$($Stem)2021.dll" $inputFile
    Build-ContractBinary "MockIl2Cpp$($Stem)6000.dll" $inputFile '/DMOCK_UNITY_6000'
    if ($Stem -eq 'CameraStack') {
        Build-ContractBinary 'MockIl2CppCameraStackStripped.dll' $inputFile '/DMOCK_STRIPPED_ENUM'
    }
}

function Invoke-ManagedContract([string]$Project, [string[]]$Libraries) {
    $managed = Join-Path $output.FullName 'managed'
    & dotnet build "$repo\tests\$Project\$Project.csproj" -c Release -o $managed --nologo -nr:false -p:UseSharedCompilation=false -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw "$Project build failed." }
    & "$managed\$Project.exe" @Libraries
    if ($LASTEXITCODE) { throw "$Project managed contract failed." }
}

$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$oldReuse = $env:MSBUILDDISABLENODEREUSE
$build = [IO.Path]::GetFullPath((Join-Path $repo 'build'))
$output = New-Item -ItemType Directory -Path (Join-Path $build ("il2cpp-" + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $env:MSBUILDDISABLENODEREUSE = '1'
    if ($Mode -eq 'Bridge') {
        Build-MockPair $Mock $Mock
        $inputs = @($Sources | ForEach-Object { "$repo\src\Il2Cpp$_.cpp" })
        if ($Name -eq 'StereoRuntimeHost') { $inputs += "$repo\src\D3D11HiddenAreaDepth.cpp", 'd3d11.lib' }
        $inputs += "$repo\tests\native\Il2Cpp$($Name)Contract.cpp"
        Build-ContractBinary "Il2Cpp$($Name)Contract.exe" $inputs
        $mockPaths = @()
        if ($PassMockPaths) {
            $mockPaths = '2021','6000' | ForEach-Object { Join-Path $output.FullName "MockIl2Cpp$Mock$_.dll" }
        }
        & ".\Il2Cpp$($Name)Contract.exe" @mockPaths
        if ($LASTEXITCODE) { throw "$Name contract failed." }
        return
    }

    $runtimes = @()
    $direct = @()
    $injected = @()
    $targets = if ($Mode -eq 'Session') { $abi.Keys } else { $Name }
    foreach ($target in $targets) {
        $definition = $abi[$target]
        if (!$definition) { throw "Unknown IL2CPP contract $target." }
        $inputs = $definition.Sources
        $dll = $definition.File
        Build-Il2CppModule $definition $tools.Compiler $output.FullName -RequireDumpbin
        Build-MockPair $definition.Mock $definition.MockSource
        $runtimes += Join-Path $output.FullName $dll
        $direct += Join-Path $output.FullName "MockIl2Cpp$($definition.Mock)2021.dll"
        $injected += Join-Path $output.FullName "MockIl2Cpp$($definition.Mock)6000.dll"
    }
    if ($Mode -eq 'Session') {
        Invoke-ManagedContract 'Il2CppVrSession' ($runtimes + $direct + $injected)
    } elseif ($Mode -eq 'Client') {
        Invoke-ManagedContract "Il2Cpp$($definition.Runtime)" ($runtimes + $direct + $injected)
    } else {
        $test = "$repo\tests\native\Il2Cpp$($Name)AbiContract.cpp"
        # Use the declared function types for both DLL and statically linked probes.
        $definition.Exports | ForEach-Object { "IL2CPP_ENTRY($($_.Split('_')[-1]), $_)" } |
            Set-Content -Encoding Ascii -LiteralPath 'Il2CppExports.inc'
        $testInclude = "/I$($output.FullName)"
        $dynamicArgs = @()
        $staticArgs = @()
        $staticFlags = @($testInclude, '/DUGEVR_STATIC_ZERO_ALLOC_PROBE')
        if ($Name -in 'AudioListener','DepthTexture','TimeAndPhysics') {
            $dynamicArgs = $runtimes + $direct + $injected
            $staticArgs = $direct + $injected
            $staticFlags += $definition.Defines
        }
        Build-ContractBinary "Il2Cpp$($Name)AbiContract.exe" $test $testInclude
        & ".\Il2Cpp$($Name)AbiContract.exe" @dynamicArgs
        if ($LASTEXITCODE) { throw "$Name dynamic contract failed." }
        if ($Name -ne 'StereoRuntime') {
            Build-ContractBinary "Il2Cpp$($Name)AbiZeroAlloc.exe" ($inputs + $test) $staticFlags
            & ".\Il2Cpp$($Name)AbiZeroAlloc.exe" @staticArgs
            if ($LASTEXITCODE) { throw "$Name zero allocation probe failed." }
        }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    $env:MSBUILDDISABLENODEREUSE = $oldReuse
    Pop-Location
    if ($output.Parent.FullName -ne $build) { throw 'Unexpected test output path.' }
    Remove-Item -LiteralPath $output.FullName -Recurse -Force
}
