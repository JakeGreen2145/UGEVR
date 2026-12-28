param([string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'build\HiddenAreaBundle'
New-Item -ItemType Directory -Force "$project\Assets\Editor","$project\Packages" | Out-Null
Copy-Item -LiteralPath "$repo\src\HiddenAreaMesh.shader" -Destination "$project\Assets" -Force
@('fileFormatVersion: 2','guid: de91e275280636643bfb1bc039e4e1f7','ShaderImporter: {}') |
    Set-Content "$project\Assets\HiddenAreaMesh.shader.meta" -Encoding Ascii
'{"dependencies":{}}' | Set-Content "$project\Packages\manifest.json" -Encoding Ascii
@'
using UnityEditor;
using UnityEngine;
public static class BuildMask
{
    public static void Run()
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/HiddenAreaMesh.shader");
        if (!shader || ShaderUtil.ShaderHasError(shader)) throw new System.Exception("Invalid shader");
        System.IO.Directory.CreateDirectory("Output");
        var bundle = new AssetBundleBuild { assetBundleName = "hiddenarea.bundle",
            assetNames = new[] { "Assets/HiddenAreaMesh.shader" } };
        if (!BuildPipeline.BuildAssetBundles("Output", new[] { bundle },
            BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.ChunkBasedCompression,
            BuildTarget.StandaloneWindows64)) throw new System.Exception("Shader bundle build failed");
    }
}
'@ | Set-Content "$project\Assets\Editor\BuildMask.cs" -Encoding Ascii
$process = Start-Process -FilePath $Editor -WindowStyle Hidden -PassThru -ArgumentList @(
    '-batchmode','-nographics','-noUpm','-quit','-projectPath',('"{0}"' -f $project),
    '-executeMethod','BuildMask.Run','-logFile',('"{0}\Editor.log"' -f $project))
$process.WaitForExit()
if ($process.ExitCode) { throw "Shader build failed. See $project\Editor.log" }
Copy-Item -LiteralPath "$project\Output\hiddenarea.bundle" -Destination "$repo\src\hiddenarea.bundle" -Force
