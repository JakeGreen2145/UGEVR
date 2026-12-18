using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class UniversalStackBuild
{
    public static void Build()
    {
        var renderer = ScriptableObject.CreateInstance<ForwardRendererData>();
        AssetDatabase.CreateAsset(renderer,"Assets/Forward.asset");
        const string root="Packages/com.unity.render-pipelines.universal";
        ResourceReloader.ReloadAllNullIn(renderer,root);
        if(renderer.shaders==null || renderer.postProcessData==null)
            throw new System.Exception("URP forward renderer resources missing");
        EditorUtility.SetDirty(renderer);
        var asset = UniversalRenderPipelineAsset.Create(renderer);
        asset.msaaSampleCount = 1;
        asset.supportsHDR = false;
        AssetDatabase.CreateAsset(asset,"Assets/Universal.asset");
        GraphicsSettings.renderPipelineAsset = asset;
        AssetDatabase.SaveAssets();
        BuildStackPlayer.BuildScene(true);
    }
}
