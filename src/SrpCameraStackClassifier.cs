using System;
using System.Collections;
using System.Collections.Generic;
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

        const string UrpCameraDataTypeName =
            "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime";

        readonly SrpCameraComponentCache cache;
        readonly Func<object, int> getRenderTypeInt;
        readonly Func<object, IList> getCameraStack;
        readonly int overlayRenderTypeValue;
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
                    overlayRenderTypeValue = Convert.ToInt32(Enum.Parse(renderTypeEnumType, "Overlay"));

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
                        int stackIndex = (!ReferenceEquals(stackBaseCamera, null) && stackBaseCamera != null)
                            ? FindOverlayStackIndex(stackBaseCamera, camera)
                            : -1;
                        return new SrpCameraClassification(
                            SrpCameraRole.Overlay, pipelineKind, id, depth, stackIndex, 0, true);
                    }

                    int overlayCount = CountActiveStackOverlays(urpData);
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
            int written;
            int required;
            bool truncated;
            bool ok = TryReadOverlayStack(baseCamera, destination, out written, out required, out truncated);
            count = ok ? written : required;
            return ok;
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
            if (!urpBound || ReferenceEquals(baseCamera, null) || baseCamera == null || !baseCamera.enabled || destination == null)
                return false;

            object urpData = LookupUrpDataCached(baseCamera, baseCamera.GetInstanceID());
            if (urpData == null || getRenderTypeInt(urpData) == overlayRenderTypeValue)
                return false;

            IList stack = getCameraStack(urpData);
            if (stack == null)
                return true;

            int destLen = destination.Length;
            var typedList = stack as List<Camera>;
            if (typedList != null)
            {
                int stackCount = typedList.Count;
                for (int i = 0; i < stackCount; ++i)
                {
                    var overlay = typedList[i];
                    if (!ReferenceEquals(overlay, null) && overlay != null && overlay.enabled)
                    {
                        if (writtenCount < destLen)
                            destination[writtenCount++] = overlay;
                        ++requiredCount;
                    }
                }
            }
            else
            {
                int stackCount = stack.Count;
                for (int i = 0; i < stackCount; ++i)
                {
                    var overlay = stack[i] as Camera;
                    if (!ReferenceEquals(overlay, null) && overlay != null && overlay.enabled)
                    {
                        if (writtenCount < destLen)
                            destination[writtenCount++] = overlay;
                        ++requiredCount;
                    }
                }
            }

            if (requiredCount > destLen)
            {
                truncated = true;
                return false;
            }
            return true;
        }

        int FindOverlayStackIndex(Camera baseCamera, Camera targetOverlay)
        {
            if (ReferenceEquals(baseCamera, null) || baseCamera == null ||
                ReferenceEquals(targetOverlay, null) || targetOverlay == null || !urpBound)
                return -1;
            object baseData = LookupUrpDataCached(baseCamera, baseCamera.GetInstanceID());
            if (baseData == null || getRenderTypeInt(baseData) == overlayRenderTypeValue)
                return -1;
            IList stack = getCameraStack(baseData);
            if (stack == null) return -1;

            int activeIdx = 0;
            var typedList = stack as List<Camera>;
            if (typedList != null)
            {
                int stackCount = typedList.Count;
                for (int i = 0; i < stackCount; ++i)
                {
                    var entry = typedList[i];
                    if (ReferenceEquals(entry, null) || entry == null || !entry.enabled) continue;
                    if (ReferenceEquals(entry, targetOverlay))
                        return activeIdx;
                    ++activeIdx;
                }
            }
            else
            {
                int stackCount = stack.Count;
                for (int i = 0; i < stackCount; ++i)
                {
                    var entry = stack[i] as Camera;
                    if (ReferenceEquals(entry, null) || entry == null || !entry.enabled) continue;
                    if (ReferenceEquals(entry, targetOverlay))
                        return activeIdx;
                    ++activeIdx;
                }
            }
            return -1;
        }

        int CountActiveStackOverlays(object baseUrpData)
        {
            IList stack = getCameraStack(baseUrpData);
            if (stack == null) return 0;
            int activeCount = 0;
            var typedList = stack as List<Camera>;
            if (typedList != null)
            {
                int n = typedList.Count;
                for (int i = 0; i < n; ++i)
                {
                    var overlay = typedList[i];
                    if (!ReferenceEquals(overlay, null) && overlay != null && overlay.enabled)
                        ++activeCount;
                }
            }
            else
            {
                int n = stack.Count;
                for (int i = 0; i < n; ++i)
                {
                    var overlay = stack[i] as Camera;
                    if (!ReferenceEquals(overlay, null) && overlay != null && overlay.enabled)
                        ++activeCount;
                }
            }
            return activeCount;
        }

        object LookupUrpDataCached(Camera camera, int instanceId)
        {
            try { return cache.Get(camera, instanceId); }
            catch { return null; }
        }

        struct CameraRole { public int Value; }
    }
}
