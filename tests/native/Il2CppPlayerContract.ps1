# Run after the controller Release build and Build-Prototype.ps1 -Il2CppOnly.
# Alternatively pass an extracted development package to test its shipped files.
param([string]$Package)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
$tools = & "$repo/scripts/Resolve-BuildTools.ps1"
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path "$repo/build/player-test-$([guid]::NewGuid())"
if ($Package) { $Package = (Resolve-Path -LiteralPath $Package).Path }
$game = New-Item -ItemType Directory -Path "$output/game"
Push-Location $game.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $flags = '/nologo','/EHsc','/std:c++17','/W4','/WX','/MD',"$PSScriptRoot/Il2CppPlayerContract.cpp"
    & $tools.Compiler @flags /LD /DTEST_GAME_ASSEMBLY /FeGameAssembly.dll
    if ($LASTEXITCODE) { throw 'Synthetic IL2CPP compilation failed.' }
    & $tools.Compiler @flags /FePlayer.exe
    if ($LASTEXITCODE) { throw 'Player fixture compilation failed.' }
    Copy-Item GameAssembly.dll UnityPlayer.dll
    $null = New-Item -ItemType Directory -Force Player_Data/il2cpp_data/Metadata
    [IO.File]::WriteAllBytes("$game/Player_Data/il2cpp_data/Metadata/global-metadata.dat", [byte[]](175,27,177,250,24,0,0,0))
    if ($Package) {
        $cli = "$Package/controller/UGEVR.Controller.dll"
        $deploy = "$Package/scripts/Deploy-Session.ps1"
        $payload = "$Package/payload-il2cpp"
    } else {
        $cli = "$repo/controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll"
        $deploy = "$repo/scripts/Deploy-Session.ps1"
        $payload = "$output/payload"
        $null = New-Item -ItemType Directory -Force "$payload/UGEVR"
        Copy-Item "$repo/build/UgevrIl2CppProxy.dll" "$payload/version.dll"
        Copy-Item -LiteralPath "$repo/build/UgevrIl2CppPlayer.dll","$repo/build/UgevrIl2CppStereoRuntime.dll","$repo/vendor/openvr_api.dll" -Destination "$payload/UGEVR"
        if (Test-Path "$repo/build/xr/UGEVR.OpenXR.dll") { Copy-Item "$repo/build/xr/UGEVR.OpenXR.dll" "$payload/UGEVR" }
        if (Test-Path "$repo/build/UgevrUnityD3D12.dll") { Copy-Item "$repo/build/UgevrUnityD3D12.dll" $payload }
    }
    $launch = & dotnet $cli launch --exe "$game/Player.exe" --session-dir "$output/session" --game-root "$game" --distribution-root $payload --deployment-script $deploy --timeout-seconds 20
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if ($LASTEXITCODE -ne 3) { throw "Expected XR refusal: $launch" }
        $session = Get-Content -Raw -LiteralPath "$output/session/session.yaml"
        if ($session -match 'cleanup_complete: "true"') { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($session -notmatch 'deployment_restored: "true"' -or $session -notmatch 'exit_code: "0"' -or
        $session -notmatch 'loader_product: "UGEVR_IL2CPP_native_x64"' -or
        ($launch -join ' ') -notmatch 'Unity XR became active' -or (Test-Path version.dll) -or (Test-Path UGEVR) -or
        (Test-Path Player_Data/Plugins/x86_64/UgevrUnityD3D12.dll)) {
        $diagnostic = Get-Content -Raw -LiteralPath "$output/session/process-stderr.log" -ErrorAction SilentlyContinue
        throw "Native player contract failed. Player $diagnostic. Launch $launch. Session $session"
    }
    'Native IL2CPP deployment, camera wait, active XR refusal and cleanup passed.'
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    Remove-Item -LiteralPath $output.FullName -Recurse -Force
}
