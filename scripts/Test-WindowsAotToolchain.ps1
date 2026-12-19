# Read-only preflight for the retained Unity 2019 Windows x64 fixture.
param([Parameter(Mandatory)][string]$EditorPath)
$ErrorActionPreference = 'Stop'
$editor = Get-Item -LiteralPath $EditorPath
$platform = 'Data/PlaybackEngines/windowsstandalonesupport'
$player = "$platform/Variations/win64_nondevelopment_il2cpp"
$pins = [ordered]@{
    'Unity.exe' = '2CC43452F150C22121A8150B50E4BBA2E40B840C1BF31CC03B7A5D215DA806E9'
    'Data/il2cpp/build/deploy/net471/il2cpp.exe' = '6868667045A0B47F68B953E76451EFC6C3F0C9E80AF4DD7008E59D640E155A01'
    "$platform/UnityEditor.WindowsStandalone.Extensions.dll" = '0CD49DC7014E11FC228D90136F0874D60E38A4BDB3D97AFD90086E30FE5FE600'
    "$platform/modules.asset" = 'F50F939D69E065ABFFC2549FC329209A6860A5C1580019653AA644004EB71B9E'
    "$player/WindowsPlayer.exe" = '927F19697FB950EF1754BAB63E28EDEBF578CEE0B1AE901CC8BD100CE040FA79'
    "$player/UnityPlayer.dll" = '38DFFE4531AAC55BCF33287C2D3713875AF554943CC5ABA9FDEFB9D2E530D4A1'
}
if ($editor.Name -ne 'Unity.exe' -or $editor.PSIsContainer) { throw 'Expected path to Unity.exe' }
foreach ($entry in $pins.GetEnumerator()) {
    $file = Join-Path $editor.DirectoryName $entry.Key
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing toolchain input $file" }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.Value) {
        throw "Different Unity toolchain input $file"
    }
}
$programs = [Environment]::GetFolderPath('ProgramFilesX86')
$vswhere = Join-Path $programs 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -products '*' -version '[16,17)' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -latest -property installationPath
if (!$vs) { throw 'Visual Studio 2019 x64 C++ component unavailable' }
$version = (Get-Content -LiteralPath "$vs/VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt" -Raw).Trim()
$vc = "$vs/VC/Tools/MSVC/$version/bin/Hostx64/x64"
$sdk = "$programs/Windows Kits/10"
foreach ($file in "$vc/cl.exe", "$vc/link.exe", "$sdk/Include/10.0.16299.0/um/Windows.h",
    "$sdk/Lib/10.0.16299.0/um/x64/kernel32.lib", "$sdk/Lib/10.0.16299.0/ucrt/x64/ucrt.lib") {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing compiler or SDK input $file" }
}
[pscustomobject]@{
    evidence = 'offline-inputs-only'
    unity = '2019.4.31f1'
    variation = 'win64_nondevelopment_il2cpp'
    msvc = $version
    sdk = '10.0.16299.0'
    sha256 = $pins
} | ConvertTo-Json
