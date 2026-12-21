using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

public static class BuildOpenVrHighDefinition
{
    public static void Build()
    {
        SrpPackages.Require("HDRP", "pre");
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

        const string root = "Packages/com.unity.render-pipelines.high-definition";
        const string profile = "Assets/DefaultSettingsVolumeProfile.asset";
        var resources = AssetDatabase.LoadMainAssetAtPath(root + "/Runtime/RenderPipelineResources/HDRenderPipelineResources.asset");
        if (!resources || !AssetDatabase.CopyAsset(root + "/Editor/RenderPipelineResources/DefaultSettingsVolumeProfile.asset", profile))
            throw new System.Exception("Missing HDRP runtime resources or volume profile");
        ResourceReloader.ReloadAllNullIn(resources, root);
        var volume = AssetDatabase.LoadAssetAtPath<VolumeProfile>(profile);
        if (!volume) throw new System.Exception("Invalid HDRP volume profile");

        // HDRP 7's wizard sets these serialized fields through internal setters.
        var asset = ScriptableObject.CreateInstance<HDRenderPipelineAsset>();
        AssetDatabase.CreateAsset(asset, "Assets/HighDefinition.asset");
        var settings = new SerializedObject(asset);
        settings.FindProperty("m_RenderPipelineResources").objectReferenceValue = resources;
        settings.FindProperty("m_DefaultVolumeProfile").objectReferenceValue = volume;
        settings.ApplyModifiedPropertiesWithoutUndo();
        // Keep the analytic color-mask oracle independent of HDRP's sample
        // volume (automatic exposure and bloom spread beyond the quads).
        var field = typeof(HDRenderPipelineAsset).GetField("m_RenderingPathDefaultCameraFrameSettings",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var frame = (FrameSettings)field.GetValue(asset);
        frame.SetEnabled(FrameSettingsField.Postprocess, false);
        frame.SetEnabled(FrameSettingsField.ExposureControl, false);
        field.SetValue(asset, frame);
        EditorUtility.SetDirty(asset);
        GraphicsSettings.renderPipelineAsset = asset;
        AssetDatabase.SaveAssets();
#if UGEVR_DIRECT_SRP
        BuildDirectIl2Cpp.BuildScene("HDRP", typeof(AuthoredHdrpEye), () => SrpPackages.Require("HDRP", "post"), DirectMono());
#else
        BuildOpenVrIl2Cpp.BuildScene("HDRP", typeof(AuthoredHdrpEye), () => SrpPackages.Require("HDRP", "post"));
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