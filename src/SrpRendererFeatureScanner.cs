using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    public readonly struct SrpRendererFeatureScanSummary
    {
        public readonly int RenderersInspected;
        public readonly int FeaturesInspected;
        public readonly int HazardsRegistered;
        public readonly bool Succeeded;

        public SrpRendererFeatureScanSummary(
            int renderersInspected,
            int featuresInspected,
            int hazardsRegistered,
            bool succeeded)
        {
            RenderersInspected = renderersInspected;
            FeaturesInspected = featuresInspected;
            HazardsRegistered = hazardsRegistered;
            Succeeded = succeeded;
        }
    }

    // Zero-hard-reference, reflection-cached scanner for URP ScriptableRendererFeature
    // instances attached to UniversalAdditionalCameraData.scriptableRenderer ->
    // rendererFeatures / m_RendererFeatures. Never clones assets; registers matching
    // VR-hazardous features into PostFxNeutralizer for reversible per-eye SetActive(false).
    public sealed class SrpRendererFeatureScanner
    {
        public const PostFxHazardKind DefaultRendererFeatureHazards =
            SrpVolumePostFxScanner.DefaultVolumeHazards |
            PostFxHazardKind.AmbientOcclusion |
            PostFxHazardKind.Bloom |
            PostFxHazardKind.FullScreenPass;

        const string UrpCameraDataTypeName =
            "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime";

        readonly Func<Camera, object> getCameraData;
        readonly Func<object, object> getScriptableRenderer;
        readonly SrpBindingCache<Func<object, IList>> renderers =
            new SrpBindingCache<Func<object, IList>>(4, BindFeaturesMember);

        public bool IsBindingValid => getCameraData != null && getScriptableRenderer != null;

        public static SrpRendererFeatureScanner CreateForUnity()
        {
            var dataType = Type.GetType(UrpCameraDataTypeName, false);
            return new SrpRendererFeatureScanner(dataType, null);
        }

        public SrpRendererFeatureScanner(
            Type additionalCameraDataType,
            Func<Camera, object> cameraDataLookup = null)
        {
            if (additionalCameraDataType == null) return;

            getCameraData = cameraDataLookup ?? SrpGuardBindings.CameraComponent(additionalCameraDataType);

            getScriptableRenderer = SrpReflection.BindObjectMember(additionalCameraDataType, "scriptableRenderer", false);
        }

        // Inspects the camera's active ScriptableRenderer and registers all VR-hazardous
        // ScriptableRendererFeatures into `neutralizer`. Runs on camera change, never per-frame.
        public SrpRendererFeatureScanSummary ScanAndRegister(Camera camera, PostFxNeutralizer neutralizer)
        {
            if (camera == null || neutralizer == null || !IsBindingValid)
                return default(SrpRendererFeatureScanSummary);

            int renderersInspected = 0;
            int featuresInspected = 0;
            int hazardsRegistered = 0;

            try
            {
                object data = getCameraData(camera);
                if (data == null)
                    return new SrpRendererFeatureScanSummary(0, 0, 0, true);

                object renderer = getScriptableRenderer(data);
                if (renderer == null)
                    return new SrpRendererFeatureScanSummary(0, 0, 0, true);

                ++renderersInspected;
                var getFeatures = renderers.Get(renderer.GetType());
                if (getFeatures == null)
                    return new SrpRendererFeatureScanSummary(renderersInspected, 0, 0, false);

                IList features = getFeatures(renderer);
                if (features == null)
                    return new SrpRendererFeatureScanSummary(renderersInspected, 0, 0, true);

                for (int i = 0; i < features.Count; ++i)
                {
                    object feature = features[i];
                    if (feature == null) continue;
                    ++featuresInspected;
                    if (neutralizer.RegisterTarget(feature))
                        ++hazardsRegistered;
                }

                return new SrpRendererFeatureScanSummary(
                    renderersInspected,
                    featuresInspected,
                    hazardsRegistered,
                    true);
            }
            catch
            {
                return new SrpRendererFeatureScanSummary(
                    renderersInspected,
                    featuresInspected,
                    hazardsRegistered,
                    false);
            }
        }

        static Func<object, IList> BindFeaturesMember(Type rendererType)
        {
            // Walk hierarchy so protected/private m_RendererFeatures on base ScriptableRenderer is found.
            for (Type cur = rendererType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                var prop = cur.GetProperty("rendererFeatures", flags);
                if (prop?.GetGetMethod(true) != null && !prop.PropertyType.IsValueType)
                {
                    var get = SrpReflection.BindObjectGetter(cur, prop, true);
                    return target => get(target) as IList;
                }
                var field = cur.GetField("m_RendererFeatures", flags);
                if (field != null && !field.FieldType.IsValueType)
                {
                    var get = SrpReflection.BindFieldGetter<object>(field);
                    return target => get(target) as IList;
                }
            }
            return null;
        }
    }
}
