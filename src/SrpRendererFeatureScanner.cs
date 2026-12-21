using System;
using System.Collections;
using System.Collections.Generic;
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

        readonly Type additionalCameraDataType;
        readonly Func<Camera, object> getCameraData;
        readonly Func<object, object> getScriptableRenderer;
        readonly Dictionary<Type, Func<object, IList>> rendererFeaturesCache =
            new Dictionary<Type, Func<object, IList>>();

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
            this.additionalCameraDataType = additionalCameraDataType;
            if (additionalCameraDataType == null) return;

            getCameraData = cameraDataLookup ?? BindUnityGetComponent(additionalCameraDataType);

            var rendererProp = additionalCameraDataType.GetProperty(
                "scriptableRenderer",
                BindingFlags.Instance | BindingFlags.Public);
            if (rendererProp != null && !rendererProp.PropertyType.IsValueType && rendererProp.CanRead)
            {
                getScriptableRenderer = SrpReflection.BindObjectGetter(rendererProp.DeclaringType, rendererProp);
            }
        }

        static Func<Camera, object> BindUnityGetComponent(Type componentType)
        {
            var method = typeof(Camera).GetMethod("GetComponent", new[] { typeof(Type) });
            if (method == null || method.IsStatic) return null;
            var typed = (Func<Camera, Type, Component>)Delegate.CreateDelegate(
                typeof(Func<Camera, Type, Component>), method);
            return cam => cam != null ? typed(cam, componentType) : null;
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
                var getFeatures = GetOrBindFeaturesAccessor(renderer.GetType());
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

        Func<object, IList> GetOrBindFeaturesAccessor(Type rendererType)
        {
            Func<object, IList> cached;
            if (rendererFeaturesCache.TryGetValue(rendererType, out cached))
                return cached;

            Func<object, IList> bound = BindFeaturesMember(rendererType);
            rendererFeaturesCache[rendererType] = bound;
            return bound;
        }

        static Func<object, IList> BindFeaturesMember(Type rendererType)
        {
            // Walk hierarchy so protected/private m_RendererFeatures on base ScriptableRenderer is found.
            for (Type cur = rendererType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                var prop = cur.GetProperty(
                    "rendererFeatures",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (prop != null && !prop.PropertyType.IsValueType && prop.CanRead)
                {
                    var getter = prop.GetGetMethod(true);
                    if (getter != null && !getter.IsStatic)
                    {
                        if (getter.IsPublic)
                        {
                            var fast = SrpReflection.BindObjectGetter(cur, prop);
                            return target => fast(target) as IList;
                        }
                        return target => getter.Invoke(target, null) as IList;
                    }
                }

                var field = cur.GetField(
                    "m_RendererFeatures",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null && !field.FieldType.IsValueType)
                    return target => field.GetValue(target) as IList;
            }

            return null;
        }
    }
}
