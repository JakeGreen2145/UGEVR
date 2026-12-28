using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    internal static partial class DynamicResolutionUpscalerConfig
    {
        static readonly string[] ScreenSpacePostFxTypeTokens =
        {
            "PostProcess",
            "Bloom",
            "TemporalAntiAliasing",
            "TAA",
            "ImageEffect",
            "AmbientOcclusion",
            "SSAO",
            "SSR",
            "MotionBlur",
            "DepthOfField",
            "Vignette",
            "ColorGrading",
            "Tonemapping",
            "Antialiasing",
            "ChromaticAberration"
        };

        internal static bool ProbeCameraHasScreenSpacePostFx(Camera camera, object pipelineAsset)
        {
            var pipelineKind = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
            // HDRP and custom SRPs run full-screen volume/post passes by default: fail closed.
            if (pipelineKind == RenderPipelineKind.HighDefinition ||
                pipelineKind == RenderPipelineKind.CustomSrp)
                return true;

            // Cannot verify absence of screen-space post-FX without a live camera: fail closed.
            if (camera == null)
                return true;

            try
            {
                var components = camera.GetComponents<Component>();
                if (components == null) return true;
                for (int i = 0; i < components.Length; ++i)
                {
                    var component = components[i];
                    if (component == null) continue;
                    var behaviour = component as Behaviour;
                    if (behaviour != null && !behaviour.enabled) continue;
                    var type = component.GetType();
                    if (pipelineKind == RenderPipelineKind.Universal &&
                        IsUrpAdditionalCameraDataWithPostFx(component, type))
                        return true;
                    if (HasOnRenderImage(type) || IsKnownScreenSpacePostFxType(type.Name))
                        return true;
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        static bool IsUrpAdditionalCameraDataWithPostFx(Component component, Type type)
        {
            if (type.Name.IndexOf("AdditionalCameraData", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (ReadBoolMember(component, type, "renderPostProcessing", "m_RenderPostProcessing", flags))
                return true;
            if (ReadNonZeroIntOrEnumMember(component, type, "antialiasing", "m_Antialiasing", flags))
                return true;
            return false;
        }

        static bool ReadBoolMember(object target, Type type, string propName, string fieldName, BindingFlags flags)
        {
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0)
            {
                object val = prop.GetValue(target, null);
                return val is bool && (bool)val;
            }
            var field = type.GetField(fieldName, flags);
            if (field != null && field.FieldType == typeof(bool))
            {
                object val = field.GetValue(target);
                return val is bool && (bool)val;
            }
            return false;
        }

        static bool ReadNonZeroIntOrEnumMember(object target, Type type, string propName, string fieldName, BindingFlags flags)
        {
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0 &&
                (prop.PropertyType == typeof(int) || prop.PropertyType.IsEnum))
            {
                object val = prop.GetValue(target, null);
                if (val != null && Convert.ToInt32(val) != 0) return true;
            }
            var field = type.GetField(fieldName, flags);
            if (field != null && (field.FieldType == typeof(int) || field.FieldType.IsEnum))
            {
                object val = field.GetValue(target);
                if (val != null && Convert.ToInt32(val) != 0) return true;
            }
            return false;
        }

        static bool HasOnRenderImage(Type type)
        {
            return type.GetMethod("OnRenderImage",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
        }

        static bool IsKnownScreenSpacePostFxType(string typeName)
        {
            if (String.IsNullOrEmpty(typeName)) return false;
            for (int i = 0; i < ScreenSpacePostFxTypeTokens.Length; ++i)
            {
                if (typeName.IndexOf(ScreenSpacePostFxTypeTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
