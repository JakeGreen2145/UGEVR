# Offline only. No editor, player or runtime invocation.
param([Parameter(Mandatory)][string]$Root, [switch]$Targets, [switch]$Series)
if ($Targets -and $Series) { throw "Select one profile" }
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$editor = 'C:\Program Files\Unity\Hub\Editor\6000.0.64f1\Editor\Unity.exe'
$data = Join-Path (Split-Path $editor -Parent) Data
$api = Join-Path $data PluginAPI
$hashes = [ordered]@{
    'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    'IUnityGraphics.h' = '691412A70DC31CDB7D866CB76BAAABBEEABF2DE7D6815A9D6925F20ECFBF5ED5'
    'IUnityGraphicsD3D12.h' = '57063498F92A453AC030721C11411CE72874BE1581D694659A4A01B52F3046AA'
}
foreach ($name in $hashes.Keys) {
    if ((Get-FileHash -LiteralPath "$api\$name").Hash -ne $hashes[$name]) { throw "Wrong header $name" }
}
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$stage = (New-Item -ItemType Directory -Path $Root).FullName
$build = (New-Item -ItemType Directory -Path "$stage\Offline").FullName
$project = "$stage\Project"
$plugin = "$project\Assets\Plugins\x86_64"
$null = New-Item -ItemType Directory -Path $plugin,"$project\Assets\Editor","$project\Packages","$project\ProjectSettings"
'{"dependencies":{}}' | Set-Content -Encoding ascii "$project\Packages\manifest.json"
'm_EditorVersion: 6000.0.64f1' | Set-Content -Encoding ascii "$project\ProjectSettings\ProjectVersion.txt"
Copy-Item -LiteralPath "$PSScriptRoot\QueueProbe.cs" -Destination "$project\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\BuildQueue.cs" -Destination "$project\Assets\Editor"
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location $build
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','/O2',"/I$api","$repo\src\D3D12Transfer.cpp")
    & $tools.Compiler /LD @flags "$PSScriptRoot\Probe.cpp" /FeUgevrV7Queue.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'Plugin compilation failed' }
    & $tools.Compiler @flags "$PSScriptRoot\Checks.cpp" d3d12.lib dxgi.lib /FeChecks.exe
    if ($LASTEXITCODE) { throw 'Fixture compilation failed' }
    foreach ($mode in 'pass','old','missing','type','swap','stale','reset','foreign','register','configure','unregister',
                      'target-pass','target-thread','target-format','target-fence','target-reset','target-stale','target-queue','target-old','target-pixels','series','series-late','series-pixels') {
        & .\Checks.exe $mode
        if ($LASTEXITCODE) { throw "WARP refusal $mode" }
    }
    $managed = "$data\Managed"
    $refs = @("$managed\UnityEngine\UnityEngine.CoreModule.dll",
              "$managed\UnityEngine\UnityEditor.CoreModule.dll",
              "$data\NetStandard\ref\2.1.0\netstandard.dll") |
        ForEach-Object { "/r:$_" }
    # Compile-time checks against the installed editor and player references.
    # These pin enum meanings only, not boot-file precedence or active mode.
    @'
using UnityEditor;
using UnityEngine.Rendering;
static class ThreadingPins
{
    public const int Split = 1 / ((int)GfxThreadingMode.SplitJobs == 6 &&
        (int)RenderingThreadingMode.NativeGraphicsJobsSplitThreading == 6 ? 1 : 0);
    public const int Threaded = 1 / ((int)GfxThreadingMode.Threaded == 2 &&
        (int)RenderingThreadingMode.MultiThreaded == 2 ? 1 : 0);
}
'@ | Set-Content -Encoding ascii ThreadingPins.cs
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /noconfig /nostdlib+ /warnaserror /target:library /out:References.dll @refs ThreadingPins.cs "$project\Assets\QueueProbe.cs" "$project\Assets\Editor\BuildQueue.cs"
    if ($LASTEXITCODE) { throw 'Reference compilation failed' }
    # Execute the actual guard and sequential receipt layout without Unity assemblies.
    @'
using System;
using System.Runtime.InteropServices;

static class CheckHost
{
    static void Check(bool expected, string version = "6000.0.64f1", bool editor = false,
                      string api = "Direct3D12", bool threaded = true, string mode = "MultiThreaded",
                      int pointer = 8, int receipt = 64)
    {
        string row;
        if (QueueHost.Accept(version, editor, api, threaded, mode, pointer, receipt, out row) != expected ||
            !row.EndsWith(" accepted=" + expected)) throw new Exception(row);
        Console.WriteLine(row);
    }

    static void Main()
    {
        Check(true, pointer: IntPtr.Size, receipt: Marshal.SizeOf(typeof(QueueHost.Receipt)));
        Check(false, version: "6000.0.63f1");
        Check(false, editor: true);
        Check(false, api: "Direct3D11");
        Check(false, threaded: false);
        Check(false, mode: "NativeGraphicsJobsSplitThreading");
        Check(false, mode: "SingleThreaded");
        Check(false, pointer: 4);
        Check(false, receipt: 60);
    }
}
'@ | Set-Content -Encoding ascii CheckHost.cs
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror /define:V7_HOST_CHECK /out:CheckHost.exe CheckHost.cs "$project\Assets\QueueProbe.cs"
    if ($LASTEXITCODE) { throw 'Guard compilation failed' }
    & .\CheckHost.exe
    if ($LASTEXITCODE) { throw 'Guard controls failed' }
    Copy-Item -LiteralPath .\UgevrV7Queue.dll -Destination $plugin
    $inputs = [ordered]@{}
    foreach ($file in (Get-ChildItem $project -File -Recurse)) {
        $inputs[$file.FullName.Substring($project.Length+1).Replace('\','/')] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    [ordered]@{ targets=$Targets.IsPresent; series=$Series.IsPresent; editor=$editor; editorHash=(Get-FileHash $editor).Hash; headers=$hashes; inputs=$inputs } |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 "$stage\preflight.json"
    "Prepared V7Queue offline $((Get-FileHash "$stage\preflight.json").Hash)"
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}
