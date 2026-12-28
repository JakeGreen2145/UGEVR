using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    internal struct SubRectParityResult
    {
        internal bool HasScreenSpacePostFx;
        internal bool MsaaParityVerified;
        internal bool ViewportParityVerified;
        internal bool VrsActive;
        internal RenderPipelineKind PipelineKind;
        internal string Reason;
    }

    // Zero-steady-state-allocation camera/pipeline parity verifier for zero-copy SubRect rendering.
    internal static class DynamicEyePostFxProbe
    {
        internal const float ViewportTolerance = 1e-4f;

        static readonly string[] ScreenSpacePostFxTypeTokens =
        {
            "PostProcess",
            "Bloom",
            "TemporalAntiAliasing",
            "TAA",
            "ImageEffect",
            "AmbientOcclusion",
            "SSAO",
            "HBAO",
            "GTAO",
            "SSR",
            "ScreenSpace",
            "Raymarch",
            "MotionBlur",
            "DepthOfField",
            "Vignette",
            "ColorGrading",
            "Tonemapping",
            "Antialiasing",
            "ChromaticAberration"
        };

        sealed class TypeInspection
        {
            internal bool BlocksSubRect;
            internal bool IsUrpAdditionalCameraData;
            internal Func<object, bool> ReadRenderPostProcessing;
            internal Func<object, bool> ReadAntialiasingNonZero;
        }

        static readonly object CacheLock = new object();
        static readonly Dictionary<Type, RenderPipelineKind> PipelineCache = new Dictionary<Type, RenderPipelineKind>();
        static readonly Dictionary<Type, TypeInspection> ComponentTypeCache = new Dictionary<Type, TypeInspection>();

        [ThreadStatic]
        static List<Component> componentScratch;

        internal static RenderPipelineKind ClassifyPipeline(object pipelineAsset)
        {
            if (pipelineAsset == null)
                return RenderPipelineKind.BuiltIn;
            var type = pipelineAsset.GetType();
            lock (CacheLock)
            {
                RenderPipelineKind cached;
                if (PipelineCache.TryGetValue(type, out cached))
                    return cached;
            }
            var classified = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
            lock (CacheLock)
            {
                PipelineCache[type] = classified;
            }
            return classified;
        }

        internal static bool IsFullNormalizedViewport(Rect rect)
        {
            return Math.Abs(rect.x) <= ViewportTolerance &&
                   Math.Abs(rect.y) <= ViewportTolerance &&
                   Math.Abs(rect.width - 1f) <= ViewportTolerance &&
                   Math.Abs(rect.height - 1f) <= ViewportTolerance;
        }

        internal static bool ProbeCameraHasScreenSpacePostFx(Camera camera, object pipelineAsset)
        {
            return ProbeCameraHasScreenSpacePostFx(camera, ClassifyPipeline(pipelineAsset));
        }

        internal static bool ProbeCameraHasScreenSpacePostFx(Camera camera, RenderPipelineKind pipelineKind)
        {
            // HDRP and custom SRPs run full-screen volume/post passes by default: fail closed.
            if (pipelineKind == RenderPipelineKind.HighDefinition ||
                pipelineKind == RenderPipelineKind.CustomSrp)
                return true;

            // Cannot verify absence of screen-space post-FX without a live camera: fail closed.
            if (camera == null)
                return true;

            var scratch = componentScratch;
            if (scratch == null)
            {
                scratch = new List<Component>(16);
                componentScratch = scratch;
            }

            try
            {
                scratch.Clear();
                camera.GetComponents<Component>(scratch);
                int count = scratch.Count;
                for (int i = 0; i < count; ++i)
                {
                    var component = scratch[i];
                    if (component == null) continue;
                    var behaviour = component as Behaviour;
                    if (behaviour != null && !behaviour.enabled) continue;
                    var info = InspectComponentType(component.GetType());
                    if (info.BlocksSubRect)
                        return true;
                    if (pipelineKind == RenderPipelineKind.Universal &&
                        info.IsUrpAdditionalCameraData &&
                        IsUrpAdditionalCameraDataWithPostFx(component, info))
                        return true;
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
            finally
            {
                scratch.Clear();
            }
        }

        // Conservative zero-copy SubRect viewport parity verifier:
        // Admits ViewportParityVerified = true ONLY when:
        //  1) Pipeline is Built-in (URP/HDRP/CustomSrp stay on pooled CAS/Bilinear).
        //  2) Source camera is non-null, non-orthographic, has no foreign targetTexture,
        //     and has a full normalized viewport rect (0, 0, 1, 1) within 1e-4f.
        //  3) MSAA parity holds (targetAntiAliasing <= 1 and (!allowMSAA || qualityAntiAliasing <= 1)).
        //  4) No enabled screen-space post-FX, OnRenderImage, PostProcessLayer, or
        //     deferred screen-space raymarch/SSR/AO scripts are attached to the camera.
        // VrsActive is propagated to SubRectAdmissionContext so Auto enforces
        // VrsActive => prefer CAS over SubRect (preserving full-target VRS shading savings),
        // while explicit UGEVR_DYNRES_UPSCALER=subrect still honors user choice when parity holds.
        internal static SubRectParityResult EvaluateSubRectParity(
            Camera camera,
            object pipelineAsset,
            int targetAntiAliasing = 1,
            int qualityAntiAliasing = 1,
            bool vrsActive = false)
        {
            var pipelineKind = ClassifyPipeline(pipelineAsset);
            var result = new SubRectParityResult
            {
                HasScreenSpacePostFx = true,
                MsaaParityVerified = false,
                ViewportParityVerified = false,
                VrsActive = vrsActive,
                PipelineKind = pipelineKind,
                Reason = "camera_missing"
            };

            if (camera == null)
                return result;

            bool hasPostFx = ProbeCameraHasScreenSpacePostFx(camera, pipelineKind);
            bool msaaVerified = targetAntiAliasing <= 1 && (!camera.allowMSAA || qualityAntiAliasing <= 1);
            result.HasScreenSpacePostFx = hasPostFx;
            result.MsaaParityVerified = msaaVerified;

            if (pipelineKind != RenderPipelineKind.BuiltIn)
            {
                result.Reason = "non_builtin_pipeline";
                return result;
            }

            if (camera.targetTexture != null)
            {
                result.Reason = "foreign_target_texture";
                return result;
            }

            if (camera.orthographic)
            {
                result.Reason = "orthographic_camera";
                return result;
            }

            if (!IsFullNormalizedViewport(camera.rect))
            {
                result.Reason = "non_full_viewport_rect";
                return result;
            }

            if (!msaaVerified)
            {
                result.Reason = "msaa_parity_unverified";
                return result;
            }

            if (hasPostFx)
            {
                result.Reason = "postfx_present";
                return result;
            }

            result.ViewportParityVerified = true;
            result.Reason = vrsActive ? "viewport_parity_verified_vrs_active" : "viewport_parity_verified";
            return result;
        }

        internal static SubRectParityResult ApplySubRectParity(
            ref SubRectAdmissionContext context,
            Camera camera,
            object pipelineAsset,
            int targetAntiAliasing = 1,
            int qualityAntiAliasing = 1,
            bool vrsActive = false)
        {
            var parity = EvaluateSubRectParity(camera, pipelineAsset, targetAntiAliasing, qualityAntiAliasing, vrsActive);
            context.HasScreenSpacePostFx = parity.HasScreenSpacePostFx;
            context.MsaaParityVerified = context.IsOpenVr && context.IsD3D11 && parity.MsaaParityVerified;
            context.ViewportParityVerified = context.IsOpenVr && context.IsD3D11 && parity.ViewportParityVerified;
            context.VrsActive = parity.VrsActive;
            return parity;
        }

        static TypeInspection InspectComponentType(Type type)
        {
            lock (CacheLock)
            {
                TypeInspection cached;
                if (ComponentTypeCache.TryGetValue(type, out cached))
                    return cached;
            }

            var info = new TypeInspection
            {
                BlocksSubRect = HasOnRenderImage(type) || IsKnownScreenSpacePostFxType(type.Name),
                IsUrpAdditionalCameraData = type.Name.IndexOf("AdditionalCameraData", StringComparison.OrdinalIgnoreCase) >= 0
            };

            if (info.IsUrpAdditionalCameraData)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                info.ReadRenderPostProcessing = BuildBoolReader(type, "renderPostProcessing", "m_RenderPostProcessing", flags);
                info.ReadAntialiasingNonZero = BuildNonZeroIntOrEnumReader(type, "antialiasing", "m_Antialiasing", flags);
            }

            lock (CacheLock)
            {
                ComponentTypeCache[type] = info;
            }
            return info;
        }

        static bool IsUrpAdditionalCameraDataWithPostFx(Component component, TypeInspection info)
        {
            if (info.ReadRenderPostProcessing != null && info.ReadRenderPostProcessing(component))
                return true;
            if (info.ReadAntialiasingNonZero != null && info.ReadAntialiasingNonZero(component))
                return true;
            return false;
        }

        static Func<object, bool> BuildBoolReader(Type type, string propName, string fieldName, BindingFlags flags)
        {
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0)
            {
                var getter = prop.GetGetMethod(true);
                if (getter != null)
                {
                    var typed = TryBindTypedBoolGetter(type, getter);
                    if (typed != null) return typed;
                }
                return target =>
                {
                    object val = prop.GetValue(target, null);
                    return val is bool && (bool)val;
                };
            }
            var field = type.GetField(fieldName, flags);
            if (field != null && field.FieldType == typeof(bool))
            {
                return target =>
                {
                    object val = field.GetValue(target);
                    return val is bool && (bool)val;
                };
            }
            return null;
        }

        static Func<object, bool> BuildNonZeroIntOrEnumReader(Type type, string propName, string fieldName, BindingFlags flags)
        {
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0 &&
                (prop.PropertyType == typeof(int) || prop.PropertyType.IsEnum))
            {
                var getter = prop.GetGetMethod(true);
                if (getter != null && prop.PropertyType == typeof(int))
                {
                    var typed = TryBindTypedIntNonZeroGetter(type, getter);
                    if (typed != null) return typed;
                }
                return target =>
                {
                    object val = prop.GetValue(target, null);
                    return val != null && Convert.ToInt32(val) != 0;
                };
            }
            var field = type.GetField(fieldName, flags);
            if (field != null && (field.FieldType == typeof(int) || field.FieldType.IsEnum))
            {
                return target =>
                {
                    object val = field.GetValue(target);
                    return val != null && Convert.ToInt32(val) != 0;
                };
            }
            return null;
        }

        static readonly MethodInfo BindBoolHelperMethod = typeof(DynamicEyePostFxProbe).GetMethod(
            "BindTypedBoolGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindIntHelperMethod = typeof(DynamicEyePostFxProbe).GetMethod(
            "BindTypedIntNonZeroGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);

        static Func<object, bool> TryBindTypedBoolGetter(Type targetType, MethodInfo getter)
        {
            try
            {
                var declaring = getter.DeclaringType ?? targetType;
                return (Func<object, bool>)BindBoolHelperMethod.MakeGenericMethod(declaring)
                    .Invoke(null, new object[] { getter });
            }
            catch (Exception)
            {
                return null;
            }
        }

        static Func<object, bool> TryBindTypedIntNonZeroGetter(Type targetType, MethodInfo getter)
        {
            try
            {
                var declaring = getter.DeclaringType ?? targetType;
                return (Func<object, bool>)BindIntHelperMethod.MakeGenericMethod(declaring)
                    .Invoke(null, new object[] { getter });
            }
            catch (Exception)
            {
                return null;
            }
        }

        static Func<object, bool> BindTypedBoolGetterGeneric<TTarget>(MethodInfo getter) where TTarget : class
        {
            var fn = (Func<TTarget, bool>)Delegate.CreateDelegate(typeof(Func<TTarget, bool>), getter);
            return target =>
            {
                var typed = target as TTarget;
                return typed != null && fn(typed);
            };
        }

        static Func<object, bool> BindTypedIntNonZeroGetterGeneric<TTarget>(MethodInfo getter) where TTarget : class
        {
            var fn = (Func<TTarget, int>)Delegate.CreateDelegate(typeof(Func<TTarget, int>), getter);
            return target =>
            {
                var typed = target as TTarget;
                return typed != null && fn(typed) != 0;
            };
        }

        static bool HasOnRenderImage(Type type)
        {
            for (Type current = type;
                 current != null &&
                 current != typeof(MonoBehaviour) &&
                 current != typeof(Behaviour) &&
                 current != typeof(Component) &&
                 current != typeof(object);
                 current = current.BaseType)
            {
                if (current.GetMethod("OnRenderImage",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null)
                    return true;
            }
            return false;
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

    internal static partial class DynamicResolutionUpscalerConfig
    {
        internal static bool ProbeCameraHasScreenSpacePostFx(Camera camera, object pipelineAsset)
        {
            return DynamicEyePostFxProbe.ProbeCameraHasScreenSpacePostFx(camera, pipelineAsset);
        }
    }
}
