param([Parameter(Mandatory)][string]$Root,
      [switch]$Il2Cpp,
      [switch]$Srp,
      [switch]$MonoSrp,
      [string]$EditorPath,
      [string]$EditorRoot,
      [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$path = [IO.Path]::GetFullPath($Root)
if ($path -notmatch '^X:\\' -or (Test-Path -LiteralPath $path)) { throw 'Choose a fresh X: project' }
if ([IO.Path]::GetTempPath() -notmatch '^X:\\' -or (Get-PSDrive C).Free -lt 10GB -or (Get-PSDrive X).Free -lt 50GB) {
    throw 'X: temp and disk floors required'
}
$toolchain = $null
if ($EditorRoot -and $Il2Cpp) { throw 'Precompiled managed assemblies are Mono-only' }
if ($MonoSrp -and (!$Srp -or $Il2Cpp -or $EditorRoot)) { throw 'Expected source-staged Mono SRP' }
if ($Srp -and !$Il2Cpp -and !$MonoSrp) { throw 'Bind the SRP scripting backend' }
if ($Il2Cpp) {
    if (!$EditorPath -or !$SdkVersion) { throw 'Bind exact AOT editor and Windows SDK' }
    $toolchain = & "$repo/scripts/Test-WindowsAotToolchain.ps1" -EditorPath $EditorPath | ConvertFrom-Json
}
$arguments = @{}
if ($SdkVersion) { $arguments.SdkVersion = $SdkVersion }
$tools = & "$repo/scripts/Resolve-BuildTools.ps1" @arguments
$null = New-Item -ItemType Directory -Path "$path/Assets/Editor","$path/Assets/Plugins/x86_64",
    "$path/Packages","$path/ProjectSettings","$path/native-build"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$path/Packages/manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$path/ProjectSettings/ProjectVersion.txt"
$builder = if ($Il2Cpp -or $MonoSrp) { 'BuildDirectIl2Cpp' } else { 'BuildDirectSimulator' }
if ($EditorRoot) {
    $data = Join-Path $EditorRoot 'Data'
    $framework = Join-Path $data 'MonoBleedingEdge/lib/mono/4.7.1-api'
    $managed = Join-Path $data 'Managed'
    $csc = Join-Path $data 'Tools/Roslyn/csc.exe'
    $entry = "$path/Assets/UgevrDirectEntry.dll"
    $common = '/nologo', '/noconfig', '/nostdlib+', '/target:library', '/warnaserror', '/deterministic',
        "/r:$framework/mscorlib.dll", "/r:$framework/System.dll", "/r:$framework/System.Core.dll",
        "/r:$managed/UnityEngine.dll"
    & $csc @common "/out:$entry" "$PSScriptRoot/DirectSimulatorEntry.cs"
    if ($LASTEXITCODE) { throw 'Direct fixture managed compile refused' }
    & $csc @common "/r:$managed/UnityEditor.dll" "/r:$entry" "/out:$path/Assets/Editor/UgevrDirectBuilder.dll" "$PSScriptRoot/BuildDirectSimulator.cs"
    if ($LASTEXITCODE) { throw 'Direct builder managed compile refused' }
} else {
    Copy-Item -LiteralPath "$PSScriptRoot/DirectSimulatorEntry.cs" -Destination "$path/Assets"
    Copy-Item -LiteralPath "$PSScriptRoot/$builder.cs" -Destination "$path/Assets/Editor"
}
$symbols = 'ENABLE_IL2CPP,UNITY_STANDALONE_WIN'
if ($Srp) {
    Copy-Item -LiteralPath "$PSScriptRoot/DirectSrpEyes.cs","$PSScriptRoot/../UnityIl2CppOpenVr/SrpEyePass.cs" -Destination "$path/Assets"
    $rsp = if ($MonoSrp) { '-define:UGEVR_DIRECT_SRP,UGEVR_STEAMXR_MONO_SRP' } else { '-define:UGEVR_DIRECT_SRP' }
    $rsp | Set-Content -Encoding ASCII "$path/Assets/csc.rsp"
    $symbols += ',UGEVR_DIRECT_SRP'
}
$sources = 'OpenXRActions','OpenXRD3D11Transfer','OpenXRFrame','OpenXRD3D11Frame','OpenXRD3D11Session','OpenXRD3D11Instance' |
    ForEach-Object { "$repo/src/$_.cpp" }
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location -LiteralPath "$path/native-build"
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT /LD /FeUgevrDirectSimulator.dll "$PSScriptRoot/DirectHost.cpp" @sources /link /Brepro d3d11.lib
    if ($LASTEXITCODE) { throw 'Direct host native compile refused' }
    if ($Il2Cpp) {
        & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /FeProjectionControls.exe "$PSScriptRoot/TestProjection.cpp"
        if ($LASTEXITCODE) { throw 'Native projection controls compile refused' }
        & ./ProjectionControls.exe
        if ($LASTEXITCODE) { throw 'Native projection controls refused' }
        $data = Join-Path (Split-Path $EditorPath -Parent) 'Data'
        $csc = Join-Path $data 'Tools/Roslyn/csc.exe'
        $managed = Join-Path $data 'Managed'
        $framework = Join-Path $data 'MonoBleedingEdge/lib/mono/4.7.1-api'
        $refs = @('mscorlib','System','System.Core' | ForEach-Object { "/r:$framework\$_.dll" })
        $refs += 'UnityEngine','UnityEngine.CoreModule' | ForEach-Object { '/r:' + (Join-Path $managed "UnityEngine\$_.dll") }
        $playerSources = @(Get-ChildItem -LiteralPath "$path/Assets" -File -Filter '*.cs' | ForEach-Object FullName)
        & $csc /nologo /noconfig /nostdlib+ /warnaserror /platform:x64 /target:library "/define:$symbols" /out:player-reference.dll @refs @playerSources
        if ($LASTEXITCODE) { throw 'Direct AOT player reference compile refused' }
        $editorSymbols = if ($Srp) { 'UNITY_EDITOR,UGEVR_DIRECT_SRP' } else { 'UNITY_EDITOR' }
        & $csc /nologo /noconfig /nostdlib+ /warnaserror /platform:x64 /target:library "/define:$editorSymbols" /out:editor-reference.dll /r:player-reference.dll @refs ("/r:$managed\UnityEditor.dll") (Join-Path $path "Assets\Editor\$builder.cs")
        if ($LASTEXITCODE) { throw 'Direct AOT editor reference compile refused' }
    }
    Copy-Item -LiteralPath 'UgevrDirectSimulator.dll' -Destination "$path/Assets/Plugins/x86_64"
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}
$inputs = [ordered]@{}
foreach ($folder in 'Assets','Packages','ProjectSettings') {
    foreach ($file in (Get-ChildItem -LiteralPath "$path/$folder" -File -Recurse | Sort-Object FullName)) {
        $inputs[$file.FullName.Substring($path.Length + 1)] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
}
[ordered]@{
    project = $path; inputs = $inputs; compiler = $tools.Compiler; sdk = $SdkVersion; toolchain = $toolchain
    compilerSha256 = (Get-FileHash -LiteralPath $tools.Compiler).Hash
    source = (& git -C $repo rev-parse HEAD); sourceDirty = [bool](& git -C $repo status --porcelain)
    executeMethod = if ($Srp) { $null } else { "$builder.Build" }
    directSrp = [bool]$Srp; directMonoSrp = [bool]$MonoSrp; runtimeAuthorized = $false
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 "$path/build-inputs.json"
