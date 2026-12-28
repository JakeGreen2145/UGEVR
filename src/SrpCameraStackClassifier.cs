using System;
using System.Collections;
using UnityEngine;

namespace Ugevr
{
    public enum SrpCameraRole
    {
        Inactive = 0,
        WorldBase = 1,
        Overlay = 2,
        OffscreenTarget = 3
    }

    public readonly struct SrpCameraClassification
    {
        public readonly SrpCameraRole Role;
        public readonly RenderPipelineKind PipelineKind;
        public readonly int CameraInstanceId;
        public readonly float Depth;
        public readonly int StackIndex;
        public readonly int OverlayCount;
        public readonly bool HasUrpCameraData;

        public bool IsActiveWorldCamera => Role == SrpCameraRole.WorldBase;
        public bool IsBaseWithStack => Role == SrpCameraRole.WorldBase && OverlayCount > 0;

        public SrpCameraClassification(
            SrpCameraRole role,
            RenderPipelineKind pipelineKind,
            int cameraInstanceId,
            float depth,
            int stackIndex,
            int overlayCount,
            bool hasUrpCameraData)
        {
            Role = role;
            PipelineKind = pipelineKind;
            CameraInstanceId = cameraInstanceId;
            Depth = depth;
            StackIndex = stackIndex;
            OverlayCount = overlayCount;
            HasUrpCameraData = hasUrpCameraData;
        }
    }

    // Zero-hard-reference, zero-alloc-steady-state camera role & URP camera-stack classifier.
    // Classifies cameras into WorldBase, Overlay, OffscreenTarget, or Inactive across URP, HDRP,
    // and Built-in RP using compiled DynamicMethod delegates and a bounded 16-slot inline cache.
    // Fails closed cleanly when URP/HDRP assemblies are absent or cameras are null/destroyed.
    public sealed class SrpCameraStackClassifier
    {
        public const int MaxCachedCameras = 16;

        internal const string UrpCameraDataTypeName =
            "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime";

        readonly SrpCameraComponentCache cache;
        readonly Func<object, int> getRenderTypeInt;
        readonly Func<object, IList> getCameraStack;
        readonly int baseRenderTypeValue, overlayRenderTypeValue;
        internal bool HasNamedRoles { get; }
        readonly bool urpBound;

        long totalClassifications;

        public bool IsUrpBound => urpBound;
        public long TotalClassifications => totalClassifications;
        public long CacheHits => cache?.Hits ?? 0;
        public long CacheMisses => cache?.Misses ?? 0;

        public static SrpCameraStackClassifier CreateForUnity()
        {
            var urpType = Type.GetType(UrpCameraDataTypeName, false);
            return new SrpCameraStackClassifier(urpType, null);
        }

        public SrpCameraStackClassifier(
            Type urpAdditionalCameraDataType,
            Func<Camera, object> urpDataLookup = null)
        {
            overlayRenderTypeValue = 1; // URP CameraRenderType.Overlay default
            if (urpAdditionalCameraDataType == null)
                return;

            try
            {
                cache = new SrpCameraComponentCache(urpAdditionalCameraDataType, urpDataLookup, MaxCachedCameras);

                var role = SrpGuardBindings.ResolveIntOrEnumMember(urpAdditionalCameraDataType, "renderType", false);
                if (!role.Found) return;
                var renderTypeEnumType = role.MemberType;
                var reader = new SrpSettingsReader<CameraRole>(urpAdditionalCameraDataType, default);
                reader.Copy(role, nameof(CameraRole.Value));
                var read = reader.Finish();
                getRenderTypeInt = data =>
                {
                    var value = new CameraRole { Value = 0 };
                    read(data, ref value);
                    return value.Value;
                };
                if (renderTypeEnumType.IsEnum && Enum.IsDefined(renderTypeEnumType, "Overlay"))
                {
                    overlayRenderTypeValue = Convert.ToInt32(Enum.Parse(renderTypeEnumType, "Overlay"));
                    if (Enum.IsDefined(renderTypeEnumType, "Base"))
                    {
                        baseRenderTypeValue = Convert.ToInt32(Enum.Parse(renderTypeEnumType, "Base"));
                        HasNamedRoles = baseRenderTypeValue != overlayRenderTypeValue;
                    }
                }

                getCameraStack = SrpReflection.BindList(urpAdditionalCameraDataType, "cameraStack", false);
                urpBound = getCameraStack != null;
            }
            catch
            {
                urpBound = false;
            }
        }

        public void ClearCache() => cache?.Clear();

        public void ResetStats()
        {
            totalClassifications = 0;
            if (cache != null) cache.Hits = cache.Misses = 0;
        }

        public SrpCameraClassification Classify(
            Camera camera,
            RenderPipelineKind pipelineKind,
            Camera stackBaseCamera = null)
        {
            ++totalClassifications;

            // UnityEngine.Object operator == handles both C# null and destroyed Unity objects.
            if (ReferenceEquals(camera, null) || camera == null)
            {
                return new SrpCameraClassification(
                    SrpCameraRole.Inactive, pipelineKind, 0, 0f, -1, 0, false);
            }

            int id = camera.GetInstanceID();
            float depth = camera.depth;

            if (!camera.enabled)
            {
                return new SrpCameraClassification(
                    SrpCameraRole.Inactive, pipelineKind, id, depth, -1, 0, false);
            }

            // Active camera targeting an explicit RenderTexture is an offscreen render camera.
            RenderTexture targetTex = camera.targetTexture;
            if (!ReferenceEquals(targetTex, null) && targetTex != null)
            {
                return new SrpCameraClassification(
                    SrpCameraRole.OffscreenTarget, pipelineKind, id, depth, -1, 0, false);
            }

            if (pipelineKind == RenderPipelineKind.Universal && urpBound)
            {
                object urpData = LookupUrpDataCached(camera, id);
                if (urpData != null)
                {
                    int renderType = getRenderTypeInt(urpData);
                    if (renderType == overlayRenderTypeValue)
                    {
                        int stackIndex = -1;
                        if (TryBaseStack(stackBaseCamera, out var stack))
                            Scan(stack, null, camera, out stackIndex);
                        return new SrpCameraClassification(
                            SrpCameraRole.Overlay, pipelineKind, id, depth, stackIndex, 0, true);
                    }

                    int overlayCount = Scan(getCameraStack(urpData), null, null, out _);
                    return new SrpCameraClassification(
                        SrpCameraRole.WorldBase, pipelineKind, id, depth, -1, overlayCount, true);
                }
            }

            // Built-in, HDRP, Custom SRP, or URP camera without UniversalAdditionalCameraData.
            return new SrpCameraClassification(
                SrpCameraRole.WorldBase, pipelineKind, id, depth, -1, 0, false);
        }

        // Zero-alloc copy of active URP overlay cameras from `baseCamera.cameraStack`
        // into caller's preallocated `destination` buffer in exact URP stack order.
        // Returns false if `destination` has insufficient capacity (never silently truncates);
        // `count` reports the full required count of eligible overlays.
        public bool TryReadOverlayStack(Camera baseCamera, Camera[] destination, out int count)
        {
            return TryReadOverlayStack(baseCamera, destination, out _, out count, out _);
        }

        // Zero-alloc copy with explicit overflow diagnostics (`writtenCount`, `requiredCount`, `truncated`).
        // Returns false with `truncated == true` and `requiredCount > destination.Length` if more
        // eligible overlays exist than destination slots.
        public bool TryReadOverlayStack(
            Camera baseCamera,
            Camera[] destination,
            out int writtenCount,
            out int requiredCount,
            out bool truncated)
        {
            writtenCount = 0;
            requiredCount = 0;
            truncated = false;
            if (destination == null || baseCamera == null || !baseCamera.enabled ||
                !TryBaseStack(baseCamera, out var stack)) return false;
            requiredCount = Scan(stack, destination, null, out _);
            writtenCount = Math.Min(requiredCount, destination.Length);
            truncated = requiredCount > writtenCount;
            return !truncated;
        }

        // Rendering requires exact raw membership, including disabled entries.
        // A failed lookup must propagate instead of admitting a camera as data-free.
        internal bool MatchesStack(Camera camera, Camera child, out object data, out object extra)
        {
            extra = null;
            data = cache.Get(camera);
            if (data == null) return ReferenceEquals(child, null);
            if (getRenderTypeInt(data) != baseRenderTypeValue) return false;
            var stack = getCameraStack(data);
            if (stack == null) return false;
            if (ReferenceEquals(child, null)) return stack.Count == 0;
            if (child == null || stack.Count != 1 || !ReferenceEquals(stack[0], child)) return false;
            extra = cache.Get(child);
            return extra != null && getRenderTypeInt(extra) == overlayRenderTypeValue;
        }

        bool TryBaseStack(Camera camera, out IList stack)
        {
            stack = null;
            if (!urpBound || camera == null) return false;
            var data = LookupUrpDataCached(camera, camera.GetInstanceID());
            if (data == null || getRenderTypeInt(data) == overlayRenderTypeValue) return false;
            stack = getCameraStack(data);
            return true;
        }

        // The index, count and bounded copy must agree on which cameras are active.
        static int Scan(IList stack, Camera[] destination, Camera find, out int index)
        {
            index = -1;
            int active = 0;
            int count = stack?.Count ?? 0;
            for (int i = 0; i < count; ++i)
            {
                var camera = stack[i] as Camera;
                if (camera == null || !camera.enabled) continue;
                if (ReferenceEquals(camera, find))
                {
                    index = active;
                    break;
                }
                if (destination != null && active < destination.Length) destination[active] = camera;
                ++active;
            }
            return active;
        }

        object LookupUrpDataCached(Camera camera, int instanceId)
        {
            try { return cache.Get(camera, instanceId); }
            catch { return null; }
        }

        struct CameraRole { public int Value; }
    }
}
