using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class BuildOpenVrUniversal
{
    public static void Build()
    {
        SrpPackages.Require("URP", "pre");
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
#if UGEVR_DIRECT_SRP
        BuildDirectIl2Cpp.BuildScene("URP", typeof(AuthoredUrpEye), () => SrpPackages.Require("URP", "post"), DirectMono());
#else
        BuildOpenVrIl2Cpp.BuildScene("URP", typeof(AuthoredUrpEye), () => SrpPackages.Require("URP", "post"));
#endif
    }

#if UGEVR_DIRECT_SRP
    static bool DirectMono()
    {
#if UGEVR_STEAMXR_MONO_SRP
        return true;
#else
        return false;
#endif
    }
#endif
}