# Offline package and WARP contract. Unity is never started.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$data = 'C:/Program Files/Unity/Hub/Editor/6000.0.64f1/Editor/Data'
$headers = @{
    'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    'IUnityGraphics.h' = '691412A70DC31CDB7D866CB76BAAABBEEABF2DE7D6815A9D6925F20ECFBF5ED5'
    'IUnityGraphicsD3D12.h' = '57063498F92A453AC030721C11411CE72874BE1581D694659A4A01B52F3046AA'
}
foreach ($name in $headers.Keys) {
    if ((Get-FileHash -LiteralPath "$data/PluginAPI/$name").Hash -ne $headers[$name]) {
        throw "Unity 6000.0.64f1 header mismatch $name"
    }
}
$tools = & "$PSScriptRoot/Resolve-BuildTools.ps1"
$out = (New-Item -ItemType Directory -Path $Root).FullName
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location $out
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) winrt)
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','/O2',"/I$data/PluginAPI")
    & $tools.Compiler @flags /LD "$repo/src/UnitySrpD3D12.cpp" /FeUgevrSrpD3D12.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'Native SRP build failed' }
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) dumpbin.exe
    $exports = & $dumpbin /nologo /exports UgevrSrpD3D12.dll
    if ($LASTEXITCODE) { throw 'Native export inspection failed' }
    $actual = @($exports | ForEach-Object {
        if ($_ -match '^\s*\d+\s+[0-9A-F]+\s+[0-9A-F]{8}\s+(\w+)\s*$') { $Matches[1] }
    } | Sort-Object)
    $expected = 'SrpCanBind','SrpCancelOffer','SrpConfirmOffer','SrpImage','SrpOffer','SrpPixels','SrpPost','SrpRead','SrpRelease','UnityPluginLoad','UnityPluginUnload'
    if (($actual -join ',') -cne ($expected -join ',')) { throw 'Unexpected native SRP exports' }
    & $tools.Compiler @flags "$repo/tests/native/UnitySrpD3D12Contract.cpp" UgevrSrpD3D12.lib d3d12.lib dxgi.lib /FeCheck.exe
    if ($LASTEXITCODE) { throw 'Native contract build failed' }
    foreach ($mode in 'stereo','abort','queue','fence','reset','issuer') {
        & ./Check.exe $mode
        if ($LASTEXITCODE) { throw "Native SRP control failed $mode" }
    }
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $sdk = & $dotnet --version
    if ($LASTEXITCODE) { throw 'Cannot identify SDK' }
    $roslyn = Join-Path (Split-Path $dotnet -Parent) "sdk/$sdk/Roslyn/bincore/csc.dll"
    $core = "$data/Managed/UnityEngine/UnityEngine.CoreModule.dll"
    $inputModule = "$data/Managed/UnityEngine/UnityEngine.InputLegacyModule.dll"
    $standard = "$data/NetStandard/ref/2.1.0/netstandard.dll"
    $sources = 'RetainedApi.cs','SrpCapture.cs','SrpD3D12.cs'
    $compile = $sources | ForEach-Object { "$repo/adapters/Il2Cpp/$_" }
    & $dotnet $roslyn /nologo /noconfig /nostdlib+ /warnaserror /target:library /out:ManagedReferenceCheck.dll "/r:$core" "/r:$inputModule" "/r:$standard" @compile
    if ($LASTEXITCODE) { throw 'Managed Unity reference compilation failed' }
    $package = (New-Item -ItemType Directory Assets/Plugins/x86_64 -Force).FullName
    Copy-Item -LiteralPath UgevrSrpD3D12.dll -Destination $package
    Copy-Item -LiteralPath $compile -Destination Assets
    $files = @('Assets/Plugins/x86_64/UgevrSrpD3D12.dll') + @($sources | ForEach-Object { "Assets/$_" })
    $hashes = [ordered]@{}
    foreach ($file in $files) { $hashes[$file] = (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() }
    $inputs = [ordered]@{}
    foreach ($file in @($compile) + @("$repo/src/UnitySrpD3D12.cpp","$repo/src/UnitySrpD3D12.h",
        "$repo/tests/native/UnitySrpD3D12Contract.cpp",$PSCommandPath,$core,$inputModule,$standard,$tools.Compiler)) {
        $inputs[(Split-Path $file -Leaf)] = (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
    }
    [ordered]@{ unity = '6000.0.64f1'; pipeline = 'URP'; inputs = $inputs; headers = $headers; exports = $actual; assets = $hashes } |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding ascii srp-d3d12-package.json
    Write-Output 'PASS SRP native and managed references. Package assets and exact hashes recorded.'
} finally {
    Pop-Location
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
}
