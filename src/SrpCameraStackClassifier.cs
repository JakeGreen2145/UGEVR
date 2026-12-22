using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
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

        struct CameraDataCacheEntry
        {
            public bool Occupied;
            public int InstanceId;
            public Camera Camera;
            public object UrpData;
        }

        readonly Func<Camera, object> getUrpCameraData;
        readonly Func<object, int> getRenderTypeInt;
        readonly Func<object, IList> getCameraStack;
        readonly int overlayRenderTypeValue;
        readonly bool urpBound;

        readonly CameraDataCacheEntry[] cache = new CameraDataCacheEntry[MaxCachedCameras];
        int cacheCount;
        int lastHitSlot = -1;
        int nextEvictSlot;

        long totalClassifications;
        long cacheHits;
        long cacheMisses;

        public bool IsUrpBound => urpBound;
        public long TotalClassifications => totalClassifications;
        public long CacheHits => cacheHits;
        public long CacheMisses => cacheMisses;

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
                getUrpCameraData = urpDataLookup ?? BindCameraGetComponent(urpAdditionalCameraDataType);
                if (getUrpCameraData == null) return;

                Type renderTypeEnumType;
                getRenderTypeInt = BindEnumIntGetter(urpAdditionalCameraDataType, "renderType", out renderTypeEnumType);
                if (renderTypeEnumType != null && renderTypeEnumType.IsEnum)
                {
                    if (Enum.IsDefined(renderTypeEnumType, "Overlay"))
                        overlayRenderTypeValue = Convert.ToInt32(Enum.Parse(renderTypeEnumType, "Overlay"));
                }

                getCameraStack = BindListGetter(urpAdditionalCameraDataType, "cameraStack");
                urpBound = getRenderTypeInt != null && getCameraStack != null;
            }
            catch
            {
                urpBound = false;
            }
        }

        public void ClearCache()
        {
            if (cacheCount > 0)
                Array.Clear(cache, 0, cacheCount);
            cacheCount = 0;
            lastHitSlot = -1;
            nextEvictSlot = 0;
        }

        public void ResetStats()
        {
            totalClassifications = 0;
            cacheHits = 0;
            cacheMisses = 0;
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
            int mru = lastHitSlot;
            if (mru >= 0 && mru < cacheCount)
            {
                ref CameraDataCacheEntry mruEntry = ref cache[mru];
                if (mruEntry.Occupied &&
                    mruEntry.InstanceId == instanceId &&
                    ReferenceEquals(mruEntry.Camera, camera))
                {
                    ++cacheHits;
                    return mruEntry.UrpData;
                }
            }

            int freeSlot = -1;
            for (int i = 0; i < cacheCount; ++i)
            {
                ref CameraDataCacheEntry entry = ref cache[i];
                if (entry.Occupied &&
                    entry.InstanceId == instanceId &&
                    ReferenceEquals(entry.Camera, camera))
                {
                    lastHitSlot = i;
                    ++cacheHits;
                    return entry.UrpData;
                }
                if (freeSlot < 0 && (!entry.Occupied || ReferenceEquals(entry.Camera, null) || entry.Camera == null))
                    freeSlot = i;
            }

            ++cacheMisses;
            object urpData = null;
            try { urpData = getUrpCameraData(camera); }
            catch { urpData = null; }

            // Insert into first free/destroyed slot, grow up to MaxCachedCameras, or evict round-robin.
            int slot = freeSlot;
            if (slot < 0)
            {
                if (cacheCount < cache.Length)
                {
                    slot = cacheCount++;
                }
                else
                {
                    slot = nextEvictSlot;
                    nextEvictSlot = (nextEvictSlot + 1) % cache.Length;
                }
            }

            ref CameraDataCacheEntry dst = ref cache[slot];
            dst.Occupied = true;
            dst.InstanceId = instanceId;
            dst.Camera = camera;
            dst.UrpData = urpData;
            lastHitSlot = slot;
            return urpData;
        }

        static Func<Camera, object> BindCameraGetComponent(Type componentType)
        {
            var getCompMethod = typeof(Component).GetMethod(
                "GetComponent",
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(Type) },
                null);
            if (getCompMethod == null) return null;

            try
            {
                var typed = (Func<Component, Type, Component>)Delegate.CreateDelegate(
                    typeof(Func<Component, Type, Component>),
                    getCompMethod);
                return cam => cam != null ? (object)typed(cam, componentType) : null;
            }
            catch
            {
                var singleArg = new object[] { componentType };
                return cam => cam != null ? getCompMethod.Invoke(cam, singleArg) : null;
            }
        }

        static Func<object, int> BindEnumIntGetter(Type targetType, string memberName, out Type memberType)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            var prop = targetType.GetProperty(memberName, flags);
            if (prop != null && prop.CanRead && (prop.PropertyType.IsEnum || prop.PropertyType == typeof(int)))
            {
                var getter = prop.GetGetMethod(false);
                if (getter != null && !getter.IsStatic)
                {
                    memberType = prop.PropertyType;
                    var dm = new DynamicMethod(
                        "Ugevr_CamStack_GetProp_" + memberName,
                        typeof(int),
                        new[] { typeof(object) },
                        targetType,
                        true);
                    var il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, prop.DeclaringType);
                    il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
                    il.Emit(OpCodes.Ret);
                    return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
                }
            }

            var field = targetType.GetField(memberName, flags);
            if (field != null && (field.FieldType.IsEnum || field.FieldType == typeof(int)))
            {
                memberType = field.FieldType;
                var dm = new DynamicMethod(
                    "Ugevr_CamStack_GetFld_" + memberName,
                    typeof(int),
                    new[] { typeof(object) },
                    targetType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
            }

            memberType = null;
            return null;
        }

        static Func<object, IList> BindListGetter(Type targetType, string memberName)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            var prop = targetType.GetProperty(memberName, flags);
            if (prop != null && prop.CanRead && typeof(IList).IsAssignableFrom(prop.PropertyType))
            {
                var getter = prop.GetGetMethod(false);
                if (getter != null && !getter.IsStatic)
                {
                    var dm = new DynamicMethod(
                        "Ugevr_CamStack_GetListProp_" + memberName,
                        typeof(IList),
                        new[] { typeof(object) },
                        targetType,
                        true);
                    var il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, prop.DeclaringType);
                    il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
                    il.Emit(OpCodes.Ret);
                    return (Func<object, IList>)dm.CreateDelegate(typeof(Func<object, IList>));
                }
            }

            var field = targetType.GetField(memberName, flags);
            if (field != null && typeof(IList).IsAssignableFrom(field.FieldType))
            {
                var dm = new DynamicMethod(
                    "Ugevr_CamStack_GetListFld_" + memberName,
                    typeof(IList),
                    new[] { typeof(object) },
                    targetType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, IList>)dm.CreateDelegate(typeof(Func<object, IList>));
            }

            return null;
        }
    }
}
