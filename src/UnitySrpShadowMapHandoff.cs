using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    public readonly struct ShadowVector4 : IEquatable<ShadowVector4>
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;
        public readonly float W;

        public ShadowVector4(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public bool Equals(ShadowVector4 other)
        {
            return X == other.X && Y == other.Y && Z == other.Z && W == other.W;
        }

        public override bool Equals(object obj)
        {
            return obj is ShadowVector4 && Equals((ShadowVector4)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X.GetHashCode();
                hash = (hash * 397) ^ Y.GetHashCode();
                hash = (hash * 397) ^ Z.GetHashCode();
                hash = (hash * 397) ^ W.GetHashCode();
                return hash;
            }
        }
    }

    public readonly struct ShadowMatrix4x4 : IEquatable<ShadowMatrix4x4>
    {
        public readonly float M00, M01, M02, M03;
        public readonly float M10, M11, M12, M13;
        public readonly float M20, M21, M22, M23;
        public readonly float M30, M31, M32, M33;

        public ShadowMatrix4x4(
            float m00, float m01, float m02, float m03,
            float m10, float m11, float m12, float m13,
            float m20, float m21, float m22, float m23,
            float m30, float m31, float m32, float m33)
        {
            M00 = m00; M01 = m01; M02 = m02; M03 = m03;
            M10 = m10; M11 = m11; M12 = m12; M13 = m13;
            M20 = m20; M21 = m21; M22 = m22; M23 = m23;
            M30 = m30; M31 = m31; M32 = m32; M33 = m33;
        }

        public bool Equals(ShadowMatrix4x4 other)
        {
            return M00 == other.M00 && M01 == other.M01 && M02 == other.M02 && M03 == other.M03 &&
                   M10 == other.M10 && M11 == other.M11 && M12 == other.M12 && M13 == other.M13 &&
                   M20 == other.M20 && M21 == other.M21 && M22 == other.M22 && M23 == other.M23 &&
                   M30 == other.M30 && M31 == other.M31 && M32 == other.M32 && M33 == other.M33;
        }

        public override bool Equals(object obj)
        {
            return obj is ShadowMatrix4x4 && Equals((ShadowMatrix4x4)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = M00.GetHashCode();
                hash = (hash * 397) ^ M11.GetHashCode();
                hash = (hash * 397) ^ M22.GetHashCode();
                hash = (hash * 397) ^ M33.GetHashCode();
                hash = (hash * 397) ^ M03.GetHashCode();
                hash = (hash * 397) ^ M13.GetHashCode();
                hash = (hash * 397) ^ M23.GetHashCode();
                return hash;
            }
        }
    }

    // Pipeline-specific global shader property names for directional shadow-map capture & handoff.
    public sealed class SrpShadowPropertyProfile
    {
        public static readonly SrpShadowPropertyProfile Urp = new SrpShadowPropertyProfile(
            "_MainLightShadowmapTexture",
            "_MainLightWorldToShadow",
            new[]
            {
                "_MainLightShadowParams",
                "_MainLightShadowmapSize",
                "_CascadeShadowSplitSpheres0",
                "_CascadeShadowSplitSpheres1",
                "_CascadeShadowSplitSpheres2",
                "_CascadeShadowSplitSpheres3",
                "_CascadeShadowSplitSphereRadii"
            });

        public static readonly SrpShadowPropertyProfile Hdrp = new SrpShadowPropertyProfile(
            "_ShadowmapAtlas",
            null,
            new[]
            {
                "_ShadowAtlasSize"
            });

        public readonly string ShadowMapTextureProperty;
        public readonly string ShadowMatrixArrayProperty;
        public readonly string[] ShadowVectorProperties;

        public SrpShadowPropertyProfile(
            string shadowMapTextureProperty,
            string shadowMatrixArrayProperty,
            string[] shadowVectorProperties)
        {
            if (string.IsNullOrEmpty(shadowMapTextureProperty))
                throw new ArgumentException("Shadow map texture property name is required.", "shadowMapTextureProperty");
            ShadowMapTextureProperty = shadowMapTextureProperty;
            ShadowMatrixArrayProperty = shadowMatrixArrayProperty;
            ShadowVectorProperties = shadowVectorProperties ?? new string[0];
        }
    }

    // Explicit pipeline-owned generation-only shadow-pass skip hook proving that Right-eye
    // shadow-map *generation* is suppressed while shadow *sampling* of the rebound Left-eye
    // atlas remains enabled, with transactional restore afterward.
    // Note: URP's UniversalAdditionalCameraData.renderShadows = false disables shadow sampling
    // as well as shadow generation and must NOT be used as a suppressor here.
    public interface ISrpShadowPassSuppressor
    {
        bool IsReady { get; }
        bool IsSuppressed { get; }
        bool SuppressRightEyeShadows(Camera rightEyeCamera);
        void RestoreRightEyeShadows();
    }

    // Optional left-eye capture gate implemented by renderer-owned suppressors so only the exact
    // authorized left-eye camera render within the active stereo pair may populate a reusable
    // shadow snapshot, and any intervening desktop/reflection/probe pass invalidates it.
    // Optional lifecycle & stereo-coverage verification gate implemented by automatic
    // Harmony shadow suppressors so Eye 0 snapshots are owned strictly by the active
    // left-eye stereo render, invalidated on any intervening non-eye shadow render,
    // and verified against the applied stereo union culling matrix and rendered cascade spheres.
    public interface ISrpLeftEyeShadowCaptureGate
    {
        void BeginLeftEyeShadowCapture(
            Camera leftEyeCamera,
            int frameCount,
            long pairGeneration,
            float[] expectedUnionCullingMatrix,
            StereoShadowCascade[] plannedCascades,
            int plannedCascadeCount,
            int expectedLightInstanceId = 0);
        bool EndLeftEyeShadowCapture(long pairGeneration);
        void InvalidateShadowCapture();
    }

    // Zero-allocation renderer-level stereo shadow coverage verification helpers used by
    // URP and HDRP Harmony shadow suppressors during Eye 0 capture.
    internal static class StereoShadowCoverageVerifier
    {
        public static bool VerifyUnionCullingMatrix(Camera camera, float[] expectedMatrix, float tolerance = 1e-4f)
        {
            if (camera == null || expectedMatrix == null || expectedMatrix.Length < 16)
                return false;
            try
            {
                Matrix4x4 actual = camera.cullingMatrix;
                for (int i = 0; i < 16; ++i)
                {
                    float e = expectedMatrix[i];
                    float a = actual[i];
                    if (float.IsNaN(e) || float.IsInfinity(e) || float.IsNaN(a) || float.IsInfinity(a))
                        return false;
                    if (Math.Abs(a - e) > tolerance)
                        return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool VerifyCascadeSpheresEnclosePlanned(
            Vector4[] renderedSpheres,
            int renderedCount,
            bool radiusIsSquared,
            StereoShadowCascade[] plannedCascades,
            int plannedCount,
            double tolerance = 1e-3)
        {
            if (renderedSpheres == null || plannedCascades == null ||
                plannedCount <= 0 || renderedCount < plannedCount ||
                renderedSpheres.Length < plannedCount || plannedCascades.Length < plannedCount)
                return false;

            for (int c = 0; c < plannedCount; ++c)
            {
                Vector4 s = renderedSpheres[c];
                if (float.IsNaN(s.x) || float.IsInfinity(s.x) ||
                    float.IsNaN(s.y) || float.IsInfinity(s.y) ||
                    float.IsNaN(s.z) || float.IsInfinity(s.z) ||
                    float.IsNaN(s.w) || float.IsInfinity(s.w))
                    return false;

                double renderedRadius = radiusIsSquared ? (s.w > 0f ? Math.Sqrt(s.w) : -1.0) : s.w;
                if (renderedRadius <= 0.0 || double.IsNaN(renderedRadius) || double.IsInfinity(renderedRadius))
                    return false;

                BoundingSphere3D planned = plannedCascades[c].CullingSphere;
                if (planned.Radius <= 0.0 || double.IsNaN(planned.Radius) || double.IsInfinity(planned.Radius))
                    return false;

                double dx = s.x - planned.Center.X;
                double dy = s.y - planned.Center.Y;
                double dz = s.z - planned.Center.Z;
                double centerDist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (centerDist + planned.Radius > renderedRadius + tolerance)
                    return false;
            }
            return true;
        }
    }

    // Zero-allocation IL-compiled stable light-identity readers for Unity SRP VisibleLight collections.
    // Extracts VisibleLight.m_InstanceId directly from URP LightData (visibleLights[mainLightIndex])
    // and HDRP CullingResults (visibleLights[lightIndex]) without boxing or heap allocation.
    internal static class SrpVisibleLightIdentity
    {
        internal delegate int RefIntReader<T>(ref T container);
        internal delegate int RefIndexedIntReader<T>(ref T container, int index);

        public static RefIntReader<TLightData> CompileLightDataMainLightIdReader<TLightData>()
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type lightDataType = typeof(TLightData);

            FieldInfo mainIdxField = lightDataType.GetField("mainLightIndex", instAny);
            PropertyInfo mainIdxProp = mainIdxField == null ? lightDataType.GetProperty("mainLightIndex", instAny) : null;
            MethodInfo mainIdxGetter = mainIdxProp != null && mainIdxProp.CanRead ? mainIdxProp.GetGetMethod(true) : null;
            if ((mainIdxField == null || mainIdxField.FieldType != typeof(int)) &&
                (mainIdxGetter == null || mainIdxGetter.ReturnType != typeof(int)))
                return null;

            FieldInfo visField = lightDataType.GetField("visibleLights", instAny);
            PropertyInfo visProp = visField == null ? lightDataType.GetProperty("visibleLights", instAny) : null;
            MethodInfo visGetter = visProp != null && visProp.CanRead ? visProp.GetGetMethod(true) : null;
            Type visType = visField != null ? visField.FieldType : (visGetter != null ? visGetter.ReturnType : null);
            if (visType == null) return null;

            VisibleLightsAccess visAccess;
            if (!TryBindVisibleLightsAccess(visType, out visAccess))
                return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ReadMainLightId_" + lightDataType.Name,
                    typeof(int),
                    new[] { lightDataType.MakeByRefType() },
                    typeof(SrpVisibleLightIdentity).Module,
                    true);
                var il = dm.GetILGenerator();
                var returnZero = il.DefineLabel();
                var locIdx = il.DeclareLocal(typeof(int));
                var locVis = il.DeclareLocal(visType);
                var locElem = il.DeclareLocal(visAccess.ElementType);

                if (!lightDataType.IsValueType)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldind_Ref);
                    il.Emit(OpCodes.Brfalse, returnZero);
                }

                // Read mainLightIndex
                EmitLoadMemberFromByRef(il, lightDataType, mainIdxField, mainIdxGetter);
                il.Emit(OpCodes.Stloc, locIdx);
                il.Emit(OpCodes.Ldloc, locIdx);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, returnZero);

                // Read visibleLights
                EmitLoadMemberFromByRef(il, lightDataType, visField, visGetter);
                il.Emit(OpCodes.Stloc, locVis);

                // Bounds check + element load + m_InstanceId extraction
                EmitReadElementInstanceId(il, visType, visAccess, locVis, locIdx, null, locElem, returnZero);

                il.MarkLabel(returnZero);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);

                return (RefIntReader<TLightData>)dm.CreateDelegate(typeof(RefIntReader<TLightData>));
            }
            catch
            {
                return null;
            }
        }

        public static RefIndexedIntReader<TCullingResults> CompileCullingResultsLightIdReader<TCullingResults>()
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type cullType = typeof(TCullingResults);

            FieldInfo visField = cullType.GetField("visibleLights", instAny);
            PropertyInfo visProp = visField == null ? cullType.GetProperty("visibleLights", instAny) : null;
            MethodInfo visGetter = visProp != null && visProp.CanRead ? visProp.GetGetMethod(true) : null;
            Type visType = visField != null ? visField.FieldType : (visGetter != null ? visGetter.ReturnType : null);
            if (visType == null) return null;

            VisibleLightsAccess visAccess;
            if (!TryBindVisibleLightsAccess(visType, out visAccess))
                return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ReadCullLightId_" + cullType.Name,
                    typeof(int),
                    new[] { cullType.MakeByRefType(), typeof(int) },
                    typeof(SrpVisibleLightIdentity).Module,
                    true);
                var il = dm.GetILGenerator();
                var returnZero = il.DefineLabel();
                var locVis = il.DeclareLocal(visType);
                var locElem = il.DeclareLocal(visAccess.ElementType);

                // index < 0 -> return 0
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, returnZero);

                if (!cullType.IsValueType)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldind_Ref);
                    il.Emit(OpCodes.Brfalse, returnZero);
                }

                // Read visibleLights
                EmitLoadMemberFromByRef(il, cullType, visField, visGetter);
                il.Emit(OpCodes.Stloc, locVis);

                // Bounds check + element load + m_InstanceId extraction
                EmitReadElementInstanceId(il, visType, visAccess, locVis, null, 1, locElem, returnZero);

                il.MarkLabel(returnZero);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);

                return (RefIndexedIntReader<TCullingResults>)dm.CreateDelegate(typeof(RefIndexedIntReader<TCullingResults>));
            }
            catch
            {
                return null;
            }
        }

        struct VisibleLightsAccess
        {
            public bool IsArray;
            public Type ElementType;
            public MethodInfo GetIsCreated;
            public MethodInfo GetLength;
            public MethodInfo GetItem;
            public FieldInfo InstanceIdField;
            public MethodInfo InstanceIdGetter;
        }

        static bool TryBindVisibleLightsAccess(Type visType, out VisibleLightsAccess access)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            access = default(VisibleLightsAccess);
            if (visType == null) return false;

            if (visType.IsArray)
            {
                access.IsArray = true;
                access.ElementType = visType.GetElementType();
            }
            else
            {
                var getLen = visType.GetMethod("get_Length", instAny, null, Type.EmptyTypes, null);
                var getItem = visType.GetMethod("get_Item", instAny, null, new[] { typeof(int) }, null);
                if (getLen == null || getLen.ReturnType != typeof(int) || getItem == null)
                    return false;
                var getCreated = visType.GetMethod("get_IsCreated", instAny, null, Type.EmptyTypes, null);
                if (getCreated != null && getCreated.ReturnType != typeof(bool))
                    getCreated = null;
                access.IsArray = false;
                access.ElementType = getItem.ReturnType;
                access.GetIsCreated = getCreated;
                access.GetLength = getLen;
                access.GetItem = getItem;
            }

            if (access.ElementType == null) return false;

            // UnityEngine.Rendering.VisibleLight exposes private int m_InstanceId.
            var idField = access.ElementType.GetField("m_InstanceId", instAny);
            if (idField != null && idField.FieldType == typeof(int))
            {
                access.InstanceIdField = idField;
                return true;
            }

            var idProp = access.ElementType.GetProperty("m_InstanceId", instAny) ??
                         access.ElementType.GetProperty("instanceId", instAny);
            var idGetter = idProp != null && idProp.CanRead ? idProp.GetGetMethod(true) : null;
            if (idGetter != null && idGetter.ReturnType == typeof(int))
            {
                access.InstanceIdGetter = idGetter;
                return true;
            }

            return false;
        }

        static void EmitLoadMemberFromByRef(ILGenerator il, Type ownerType, FieldInfo field, MethodInfo getter)
        {
            il.Emit(OpCodes.Ldarg_0);
            if (!ownerType.IsValueType)
                il.Emit(OpCodes.Ldind_Ref);

            if (field != null)
                il.Emit(OpCodes.Ldfld, field);
            else if (ownerType.IsValueType)
                il.Emit(OpCodes.Call, getter);
            else
                il.Emit(OpCodes.Callvirt, getter);
        }

        static void EmitReadElementInstanceId(
            ILGenerator il,
            Type visType,
            VisibleLightsAccess access,
            LocalBuilder locVis,
            LocalBuilder locIdx,
            int? argIdx,
            LocalBuilder locElem,
            Label returnZero)
        {
            if (access.IsArray)
            {
                il.Emit(OpCodes.Ldloc, locVis);
                il.Emit(OpCodes.Brfalse, returnZero);

                EmitLoadIndex(il, locIdx, argIdx);
                il.Emit(OpCodes.Ldloc, locVis);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Bge, returnZero);

                il.Emit(OpCodes.Ldloc, locVis);
                EmitLoadIndex(il, locIdx, argIdx);
                if (access.ElementType.IsValueType)
                    il.Emit(OpCodes.Ldelem, access.ElementType);
                else
                    il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Stloc, locElem);
            }
            else if (visType.IsValueType)
            {
                if (access.GetIsCreated != null)
                {
                    il.Emit(OpCodes.Ldloca, locVis);
                    il.Emit(OpCodes.Call, access.GetIsCreated);
                    il.Emit(OpCodes.Brfalse, returnZero);
                }

                EmitLoadIndex(il, locIdx, argIdx);
                il.Emit(OpCodes.Ldloca, locVis);
                il.Emit(OpCodes.Call, access.GetLength);
                il.Emit(OpCodes.Bge, returnZero);

                il.Emit(OpCodes.Ldloca, locVis);
                EmitLoadIndex(il, locIdx, argIdx);
                il.Emit(OpCodes.Call, access.GetItem);
                il.Emit(OpCodes.Stloc, locElem);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, locVis);
                il.Emit(OpCodes.Brfalse, returnZero);

                if (access.GetIsCreated != null)
                {
                    il.Emit(OpCodes.Ldloc, locVis);
                    il.Emit(OpCodes.Callvirt, access.GetIsCreated);
                    il.Emit(OpCodes.Brfalse, returnZero);
                }

                EmitLoadIndex(il, locIdx, argIdx);
                il.Emit(OpCodes.Ldloc, locVis);
                il.Emit(OpCodes.Callvirt, access.GetLength);
                il.Emit(OpCodes.Bge, returnZero);

                il.Emit(OpCodes.Ldloc, locVis);
                EmitLoadIndex(il, locIdx, argIdx);
                il.Emit(OpCodes.Callvirt, access.GetItem);
                il.Emit(OpCodes.Stloc, locElem);
            }

            if (access.ElementType.IsValueType)
            {
                il.Emit(OpCodes.Ldloca, locElem);
                if (access.InstanceIdField != null)
                    il.Emit(OpCodes.Ldfld, access.InstanceIdField);
                else
                    il.Emit(OpCodes.Call, access.InstanceIdGetter);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, locElem);
                il.Emit(OpCodes.Brfalse, returnZero);
                il.Emit(OpCodes.Ldloc, locElem);
                if (access.InstanceIdField != null)
                    il.Emit(OpCodes.Ldfld, access.InstanceIdField);
                else
                    il.Emit(OpCodes.Callvirt, access.InstanceIdGetter);
            }
            il.Emit(OpCodes.Ret);
        }

        static void EmitLoadIndex(ILGenerator il, LocalBuilder locIdx, int? argIdx)
        {
            if (locIdx != null)
                il.Emit(OpCodes.Ldloc, locIdx);
            else
                il.Emit(OpCodes.Ldarg, argIdx.Value);
        }
    }

    // Low-level GPU/global-shader bridge for shadow-map snapshot and right-eye rebinding.
    // Implementations must keep steady-state capture/bind/release paths allocation-free.
    public interface ISrpShadowGlobalBridge
    {
        bool IsValid { get; }
        int PropertyToId(string propertyName);
        object GetGlobalTexture(int propertyId);
        void SetGlobalTexture(int propertyId, object texture);
        bool CopyShadowTexture(object sourceTexture, ref object capturedTarget);
        void ReleaseShadowTexture(ref object capturedTarget);
        bool TryReadGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] destination, out int count);
        void SetGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] matrices, int count);
        ShadowVector4 GetGlobalVector(int propertyId);
        void SetGlobalVector(int propertyId, ShadowVector4 value);
    }

    // Concrete, zero-alloc-steady-state ISrpShadowMapHandoff implementation for URP/HDRP/Custom SRP.
    // Captures the Left eye's rendered directional shadow-map texture + cascade matrices/vectors into
    // a reusable GPU target, rebinds them for Right-eye sampling (record-before-mutate with full
    // reverse-order rollback on partial bind fault), and restores original global shader bindings
    // cleanly on ReleaseCapturedShadows() / Dispose().
    public sealed class UnitySrpShadowMapHandoff : ISrpShadowMapHandoff, IDisposable
    {
        // URP stores 4 cascades + 1 sentinel zero matrix = 5 entries in _MainLightWorldToShadow.
        public const int MaxShadowMatrices = 5;

        readonly ISrpShadowGlobalBridge bridge;
        readonly int shadowMapPropId;
        readonly int matrixArrayPropId;
        readonly int[] vectorPropIds;

        readonly ShadowMatrix4x4[] capturedMatrices = new ShadowMatrix4x4[MaxShadowMatrices];
        readonly ShadowMatrix4x4[] priorMatrices = new ShadowMatrix4x4[MaxShadowMatrices];
        readonly ShadowVector4[] capturedVectors;
        readonly ShadowVector4[] priorVectors;

        object capturedTexture;
        object priorTexture;
        int capturedMatrixCount;
        int priorMatrixCount;
        int capturedCascadeCount;
        bool hasCapturedShadowMaps;
        bool hasBoundRightEye;
        bool hasPriorSnapshot;
        bool disposed;

        long captureCount;
        long bindCount;
        long releaseCount;
        long faultCount;

        public bool IsReady
        {
            get
            {
                if (disposed || bridge == null || shadowMapPropId < 0) return false;
                try { return bridge.IsValid; }
                catch { return false; }
            }
        }
        public bool HasCapturedShadowMaps => !disposed && hasCapturedShadowMaps && capturedTexture != null;
        public bool HasBoundRightEye => !disposed && hasBoundRightEye;
        public int CapturedCascadeCount => capturedCascadeCount;
        public long CaptureCount => captureCount;
        public long BindCount => bindCount;
        public long ReleaseCount => releaseCount;
        public long FaultCount => faultCount;

        public UnitySrpShadowMapHandoff(ISrpShadowGlobalBridge bridge, SrpShadowPropertyProfile profile = null)
        {
            this.bridge = bridge ?? throw new ArgumentNullException("bridge");
            var effectiveProfile = profile ?? SrpShadowPropertyProfile.Urp;

            shadowMapPropId = bridge.IsValid ? bridge.PropertyToId(effectiveProfile.ShadowMapTextureProperty) : -1;
            matrixArrayPropId = bridge.IsValid && !string.IsNullOrEmpty(effectiveProfile.ShadowMatrixArrayProperty)
                ? bridge.PropertyToId(effectiveProfile.ShadowMatrixArrayProperty)
                : -1;

            int vecCount = effectiveProfile.ShadowVectorProperties.Length;
            vectorPropIds = new int[vecCount];
            capturedVectors = new ShadowVector4[vecCount];
            priorVectors = new ShadowVector4[vecCount];

            if (bridge.IsValid)
            {
                for (int i = 0; i < vecCount; ++i)
                    vectorPropIds[i] = bridge.PropertyToId(effectiveProfile.ShadowVectorProperties[i]);
            }
            else
            {
                for (int i = 0; i < vecCount; ++i)
                    vectorPropIds[i] = -1;
            }
        }

        public bool CaptureLeftEyeShadows(int cascadeCount)
        {
            try
            {
                if (!IsReady || cascadeCount <= 0 || cascadeCount > StereoShadowCascadePlanner.MaxCascades)
                {
                    hasCapturedShadowMaps = false;
                    capturedCascadeCount = 0;
                    return false;
                }

                if (hasBoundRightEye || hasPriorSnapshot)
                    ReleaseCapturedShadows();
            }
            catch
            {
                ++faultCount;
                hasCapturedShadowMaps = false;
                capturedCascadeCount = 0;
                return false;
            }

            try
            {
                object sourceTex = bridge.GetGlobalTexture(shadowMapPropId);
                if (sourceTex == null)
                {
                    hasCapturedShadowMaps = false;
                    capturedCascadeCount = 0;
                    return false;
                }

                if (matrixArrayPropId >= 0)
                {
                    int matCount;
                    if (!bridge.TryReadGlobalMatrixArray(matrixArrayPropId, capturedMatrices, out matCount) ||
                        matCount <= 0 || matCount > MaxShadowMatrices)
                    {
                        hasCapturedShadowMaps = false;
                        capturedCascadeCount = 0;
                        capturedMatrixCount = 0;
                        return false;
                    }
                    capturedMatrixCount = matCount;
                }
                else
                {
                    capturedMatrixCount = 0;
                }

                if (!bridge.CopyShadowTexture(sourceTex, ref capturedTexture) || capturedTexture == null)
                {
                    hasCapturedShadowMaps = false;
                    capturedCascadeCount = 0;
                    return false;
                }

                for (int i = 0; i < vectorPropIds.Length; ++i)
                {
                    if (vectorPropIds[i] >= 0)
                        capturedVectors[i] = bridge.GetGlobalVector(vectorPropIds[i]);
                }

                hasCapturedShadowMaps = true;
                capturedCascadeCount = cascadeCount;
                ++captureCount;
                return true;
            }
            catch
            {
                ++faultCount;
                hasCapturedShadowMaps = false;
                capturedCascadeCount = 0;
                return false;
            }
        }

        public bool BindCapturedShadowsForRightEye()
        {
            if (!IsReady || !hasCapturedShadowMaps || capturedTexture == null)
                return false;

            if (hasBoundRightEye)
                return true;

            // Record prior global shader state BEFORE mutating any global property.
            try
            {
                priorTexture = bridge.GetGlobalTexture(shadowMapPropId);
                if (matrixArrayPropId >= 0 && capturedMatrixCount > 0)
                {
                    int priorCount;
                    if (!bridge.TryReadGlobalMatrixArray(matrixArrayPropId, priorMatrices, out priorCount) ||
                        priorCount <= 0 || priorCount > MaxShadowMatrices)
                    {
                        // Refuse bind if prior shadow matrices cannot be read: proceeding would
                        // lose the state needed to restore the original global binding.
                        priorTexture = null;
                        priorMatrixCount = 0;
                        return false;
                    }
                    priorMatrixCount = priorCount;
                }
                else
                {
                    priorMatrixCount = 0;
                }

                for (int i = 0; i < vectorPropIds.Length; ++i)
                {
                    if (vectorPropIds[i] >= 0)
                        priorVectors[i] = bridge.GetGlobalVector(vectorPropIds[i]);
                }
            }
            catch
            {
                ++faultCount;
                priorTexture = null;
                priorMatrixCount = 0;
                return false;
            }

            // Record restore intent BEFORE calling each setter so that even if a setter
            // mutates global state and then throws, rollback still restores that property.
            bool wroteTexture = false;
            bool wroteMatrices = false;
            int vectorsWritten = 0;

            try
            {
                hasPriorSnapshot = true;
                wroteTexture = true;
                bridge.SetGlobalTexture(shadowMapPropId, capturedTexture);

                if (matrixArrayPropId >= 0 && capturedMatrixCount > 0)
                {
                    wroteMatrices = true;
                    bridge.SetGlobalMatrixArray(matrixArrayPropId, capturedMatrices, capturedMatrixCount);
                }

                for (int i = 0; i < vectorPropIds.Length; ++i)
                {
                    vectorsWritten = i + 1;
                    if (vectorPropIds[i] >= 0)
                        bridge.SetGlobalVector(vectorPropIds[i], capturedVectors[i]);
                }

                hasBoundRightEye = true;
                ++bindCount;
                return true;
            }
            catch
            {
                ++faultCount;
                RestoreWrittenGlobalsReverse(wroteTexture, wroteMatrices, vectorsWritten);
                hasBoundRightEye = false;
                hasPriorSnapshot = false;
                priorTexture = null;
                priorMatrixCount = 0;
                return false;
            }
        }

        public void ReleaseCapturedShadows()
        {
            if (hasPriorSnapshot)
            {
                RestoreWrittenGlobalsReverse(true, matrixArrayPropId >= 0 && capturedMatrixCount > 0, vectorPropIds.Length);
                hasPriorSnapshot = false;
                priorTexture = null;
                priorMatrixCount = 0;
            }

            bool hadState = hasCapturedShadowMaps || hasBoundRightEye;
            hasBoundRightEye = false;
            hasCapturedShadowMaps = false;
            capturedCascadeCount = 0;
            capturedMatrixCount = 0;
            if (hadState)
                ++releaseCount;
        }

        public void Dispose()
        {
            if (disposed) return;
            try
            {
                ReleaseCapturedShadows();
            }
            finally
            {
                disposed = true;
                try
                {
                    if (bridge != null)
                        bridge.ReleaseShadowTexture(ref capturedTexture);
                }
                catch
                {
                    ++faultCount;
                    capturedTexture = null;
                }
            }
        }

        void RestoreWrittenGlobalsReverse(bool restoreTexture, bool restoreMatrices, int vectorsWritten)
        {
            // Restore independently in reverse order so a single fault never skips remaining properties.
            for (int i = vectorsWritten - 1; i >= 0; --i)
            {
                if (vectorPropIds[i] < 0) continue;
                try { bridge.SetGlobalVector(vectorPropIds[i], priorVectors[i]); }
                catch { ++faultCount; }
            }

            if (restoreMatrices && matrixArrayPropId >= 0 && priorMatrixCount > 0)
            {
                try { bridge.SetGlobalMatrixArray(matrixArrayPropId, priorMatrices, priorMatrixCount); }
                catch { ++faultCount; }
            }

            if (restoreTexture && shadowMapPropId >= 0)
            {
                try { bridge.SetGlobalTexture(shadowMapPropId, priorTexture); }
                catch { ++faultCount; }
            }
        }
    }

    // Production ISrpShadowGlobalBridge backed by UnityEngine.Shader global texture/matrix/vector
    // getters & setters and Graphics.CopyTexture via compiled DynamicMethod delegates.
    // Fails closed (IsValid == false) if any required Unity API is missing, and performs 0 B
    // steady-state allocations after warm-up.
    public sealed class UnityShaderShadowGlobalBridge : ISrpShadowGlobalBridge
    {
        readonly Func<string, int> propertyToId;
        readonly Func<int, object> getGlobalTexture;
        readonly Action<int, object> setGlobalTexture;
        readonly Func<int, ShadowVector4> getGlobalVector;
        readonly Action<int, ShadowVector4> setGlobalVector;
        readonly Func<int, ShadowMatrix4x4[], int> readMatrixArray;
        readonly Action<int, ShadowMatrix4x4[], int> writeMatrixArray;
        readonly Action<object, object> copyTexture;
        readonly Func<object, int> getTexWidth;
        readonly Func<object, int> getTexHeight;
        readonly Func<object, object> createMatchingRt;
        readonly Action<object> releaseRt;
        readonly bool valid;

        object cachedTarget;
        int cachedTargetWidth;
        int cachedTargetHeight;

        public bool IsValid => valid;

        public static UnityShaderShadowGlobalBridge CreateForUnity()
        {
            var coreAsm = typeof(Camera).Assembly;
            Type shaderType = coreAsm.GetType("UnityEngine.Shader", false) ??
                              Type.GetType("UnityEngine.Shader, UnityEngine.CoreModule", false) ??
                              Type.GetType("UnityEngine.Shader, UnityEngine", false);
            Type graphicsType = coreAsm.GetType("UnityEngine.Graphics", false) ??
                                Type.GetType("UnityEngine.Graphics, UnityEngine.CoreModule", false) ??
                                Type.GetType("UnityEngine.Graphics, UnityEngine", false);
            Type rtType = coreAsm.GetType("UnityEngine.RenderTexture", false) ??
                          Type.GetType("UnityEngine.RenderTexture, UnityEngine.CoreModule", false) ??
                          Type.GetType("UnityEngine.RenderTexture, UnityEngine", false);
            Type texType = coreAsm.GetType("UnityEngine.Texture", false) ??
                           Type.GetType("UnityEngine.Texture, UnityEngine.CoreModule", false) ??
                           Type.GetType("UnityEngine.Texture, UnityEngine", false);
            Type matType = coreAsm.GetType("UnityEngine.Matrix4x4", false) ??
                           Type.GetType("UnityEngine.Matrix4x4, UnityEngine.CoreModule", false) ??
                           Type.GetType("UnityEngine.Matrix4x4, UnityEngine", false);
            Type vecType = coreAsm.GetType("UnityEngine.Vector4", false) ??
                           Type.GetType("UnityEngine.Vector4, UnityEngine.CoreModule", false) ??
                           Type.GetType("UnityEngine.Vector4, UnityEngine", false);

            return new UnityShaderShadowGlobalBridge(shaderType, graphicsType, rtType, texType, matType, vecType);
        }

        public UnityShaderShadowGlobalBridge(
            Type shaderType,
            Type graphicsType,
            Type renderTextureType,
            Type textureType,
            Type matrixType,
            Type vectorType)
        {
            if (shaderType == null || graphicsType == null || renderTextureType == null ||
                textureType == null || matrixType == null || vectorType == null)
                return;

            try
            {
                const BindingFlags pubStatic = BindingFlags.Public | BindingFlags.Static;
                const BindingFlags pubInst = BindingFlags.Public | BindingFlags.Instance;

                var propToIdMethod = shaderType.GetMethod("PropertyToID", pubStatic, null, new[] { typeof(string) }, null);
                var getTexMethod = shaderType.GetMethod("GetGlobalTexture", pubStatic, null, new[] { typeof(int) }, null);
                var setTexMethod = shaderType.GetMethod("SetGlobalTexture", pubStatic, null, new[] { typeof(int), textureType }, null);
                var getVecMethod = shaderType.GetMethod("GetGlobalVector", pubStatic, null, new[] { typeof(int) }, null);
                var setVecMethod = shaderType.GetMethod("SetGlobalVector", pubStatic, null, new[] { typeof(int), vectorType }, null);

                var listMatType = typeof(List<>).MakeGenericType(matrixType);
                var getMatListMethod = shaderType.GetMethod("GetGlobalMatrixArray", pubStatic, null, new[] { typeof(int), listMatType }, null);
                var setMatListMethod = shaderType.GetMethod("SetGlobalMatrixArray", pubStatic, null, new[] { typeof(int), listMatType }, null);
                var copyTexMethod = graphicsType.GetMethod("CopyTexture", pubStatic, null, new[] { textureType, textureType }, null);

                var widthProp = textureType.GetProperty("width", pubInst);
                var heightProp = textureType.GetProperty("height", pubInst);
                var releaseMethod = renderTextureType.GetMethod("Release", pubInst, null, Type.EmptyTypes, null);

                if (propToIdMethod == null || getTexMethod == null || setTexMethod == null ||
                    getVecMethod == null || setVecMethod == null ||
                    getMatListMethod == null || setMatListMethod == null ||
                    copyTexMethod == null || widthProp == null || heightProp == null || releaseMethod == null)
                    return;

                propertyToId = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), propToIdMethod);
                getGlobalTexture = CompileGetGlobalTexture(getTexMethod);
                setGlobalTexture = CompileSetGlobalTexture(setTexMethod, textureType);
                getGlobalVector = CompileGetGlobalVector(getVecMethod, vectorType);
                setGlobalVector = CompileSetGlobalVector(setVecMethod, vectorType);
                copyTexture = CompileCopyTexture(copyTexMethod, textureType);
                getTexWidth = SrpReflection.BindGetter<int>(widthProp.DeclaringType, widthProp);
                getTexHeight = SrpReflection.BindGetter<int>(heightProp.DeclaringType, heightProp);
                releaseRt = CompileVoidInstanceCall(releaseMethod, renderTextureType);
                createMatchingRt = BindCreateMatchingRt(renderTextureType, widthProp, heightProp);

                var scratchList = Activator.CreateInstance(listMatType, new object[] { UnitySrpShadowMapHandoff.MaxShadowMatrices });
                readMatrixArray = CompileReadMatrixList(getMatListMethod, listMatType, matrixType, scratchList);
                writeMatrixArray = CompileWriteMatrixList(setMatListMethod, listMatType, matrixType, scratchList);

                valid = propertyToId != null &&
                        getGlobalTexture != null &&
                        setGlobalTexture != null &&
                        getGlobalVector != null &&
                        setGlobalVector != null &&
                        readMatrixArray != null &&
                        writeMatrixArray != null &&
                        copyTexture != null &&
                        getTexWidth != null &&
                        getTexHeight != null &&
                        createMatchingRt != null &&
                        releaseRt != null;
            }
            catch
            {
                valid = false;
            }
        }

        public int PropertyToId(string propertyName) => valid ? propertyToId(propertyName) : -1;
        public object GetGlobalTexture(int propertyId) => valid ? getGlobalTexture(propertyId) : null;
        public void SetGlobalTexture(int propertyId, object texture) { if (valid) setGlobalTexture(propertyId, texture); }

        public bool CopyShadowTexture(object sourceTexture, ref object capturedTarget)
        {
            if (!valid || sourceTexture == null) return false;
            int srcW = getTexWidth(sourceTexture);
            int srcH = getTexHeight(sourceTexture);
            if (srcW <= 0 || srcH <= 0) return false;

            bool sameCachedTarget = capturedTarget != null &&
                                    ReferenceEquals(capturedTarget, cachedTarget) &&
                                    cachedTargetWidth == srcW &&
                                    cachedTargetHeight == srcH;
            if (!sameCachedTarget &&
                (capturedTarget == null || getTexWidth(capturedTarget) != srcW || getTexHeight(capturedTarget) != srcH))
            {
                ReleaseShadowTexture(ref capturedTarget);
                capturedTarget = createMatchingRt(sourceTexture);
                if (capturedTarget == null) return false;
                cachedTarget = capturedTarget;
                cachedTargetWidth = getTexWidth(capturedTarget);
                cachedTargetHeight = getTexHeight(capturedTarget);
            }

            copyTexture(sourceTexture, capturedTarget);
            return true;
        }

        public void ReleaseShadowTexture(ref object capturedTarget)
        {
            var rt = capturedTarget;
            capturedTarget = null;
            if (ReferenceEquals(rt, cachedTarget))
            {
                cachedTarget = null;
                cachedTargetWidth = 0;
                cachedTargetHeight = 0;
            }
            if (rt != null && releaseRt != null)
                releaseRt(rt);
        }

        public bool TryReadGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] destination, out int count)
        {
            if (!valid || destination == null || destination.Length == 0)
            {
                count = 0;
                return false;
            }
            count = readMatrixArray(propertyId, destination);
            return count > 0;
        }

        public void SetGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] matrices, int count)
        {
            if (valid && matrices != null && count > 0)
                writeMatrixArray(propertyId, matrices, count);
        }

        public ShadowVector4 GetGlobalVector(int propertyId) => valid ? getGlobalVector(propertyId) : default(ShadowVector4);
        public void SetGlobalVector(int propertyId, ShadowVector4 value) { if (valid) setGlobalVector(propertyId, value); }

        static Func<int, object> CompileGetGlobalTexture(MethodInfo method)
        {
            var dm = new DynamicMethod("Ugevr_GetGlobalTex", typeof(object), new[] { typeof(int) }, typeof(UnityShaderShadowGlobalBridge), true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Ret);
            return (Func<int, object>)dm.CreateDelegate(typeof(Func<int, object>));
        }

        static Action<int, object> CompileSetGlobalTexture(MethodInfo method, Type texType)
        {
            var dm = new DynamicMethod("Ugevr_SetGlobalTex", typeof(void), new[] { typeof(int), typeof(object) }, typeof(UnityShaderShadowGlobalBridge), true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, texType);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Ret);
            return (Action<int, object>)dm.CreateDelegate(typeof(Action<int, object>));
        }

        static Func<int, ShadowVector4> CompileGetGlobalVector(MethodInfo method, Type vecType)
        {
            var fx = vecType.GetField("x", BindingFlags.Public | BindingFlags.Instance);
            var fy = vecType.GetField("y", BindingFlags.Public | BindingFlags.Instance);
            var fz = vecType.GetField("z", BindingFlags.Public | BindingFlags.Instance);
            var fw = vecType.GetField("w", BindingFlags.Public | BindingFlags.Instance);
            var ctor = typeof(ShadowVector4).GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
            if (fx == null || fy == null || fz == null || fw == null || ctor == null) return null;

            var dm = new DynamicMethod("Ugevr_GetGlobalVec", typeof(ShadowVector4), new[] { typeof(int) }, typeof(UnityShaderShadowGlobalBridge), true);
            var il = dm.GetILGenerator();
            var local = il.DeclareLocal(vecType);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Stloc, local);
            il.Emit(OpCodes.Ldloca, local); il.Emit(OpCodes.Ldfld, fx);
            il.Emit(OpCodes.Ldloca, local); il.Emit(OpCodes.Ldfld, fy);
            il.Emit(OpCodes.Ldloca, local); il.Emit(OpCodes.Ldfld, fz);
            il.Emit(OpCodes.Ldloca, local); il.Emit(OpCodes.Ldfld, fw);
            il.Emit(OpCodes.Newobj, ctor);
            il.Emit(OpCodes.Ret);
            return (Func<int, ShadowVector4>)dm.CreateDelegate(typeof(Func<int, ShadowVector4>));
        }

        static Action<int, ShadowVector4> CompileSetGlobalVector(MethodInfo method, Type vecType)
        {
            var vecCtor = vecType.GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
            var fx = typeof(ShadowVector4).GetField("X", BindingFlags.Public | BindingFlags.Instance);
            var fy = typeof(ShadowVector4).GetField("Y", BindingFlags.Public | BindingFlags.Instance);
            var fz = typeof(ShadowVector4).GetField("Z", BindingFlags.Public | BindingFlags.Instance);
            var fw = typeof(ShadowVector4).GetField("W", BindingFlags.Public | BindingFlags.Instance);
            if (vecCtor == null || fx == null || fy == null || fz == null || fw == null) return null;

            var dm = new DynamicMethod("Ugevr_SetGlobalVec", typeof(void), new[] { typeof(int), typeof(ShadowVector4) }, typeof(UnityShaderShadowGlobalBridge), true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarga_S, 1); il.Emit(OpCodes.Ldfld, fx);
            il.Emit(OpCodes.Ldarga_S, 1); il.Emit(OpCodes.Ldfld, fy);
            il.Emit(OpCodes.Ldarga_S, 1); il.Emit(OpCodes.Ldfld, fz);
            il.Emit(OpCodes.Ldarga_S, 1); il.Emit(OpCodes.Ldfld, fw);
            il.Emit(OpCodes.Newobj, vecCtor);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Ret);
            return (Action<int, ShadowVector4>)dm.CreateDelegate(typeof(Action<int, ShadowVector4>));
        }

        static Action<object, object> CompileCopyTexture(MethodInfo method, Type texType)
        {
            var dm = new DynamicMethod("Ugevr_CopyTex", typeof(void), new[] { typeof(object), typeof(object) }, typeof(UnityShaderShadowGlobalBridge), true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Castclass, texType);
            il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Castclass, texType);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Ret);
            return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
        }

        static Action<object> CompileVoidInstanceCall(MethodInfo method, Type instanceType)
        {
            var dm = new DynamicMethod("Ugevr_VoidInst_" + method.Name, typeof(void), new[] { typeof(object) }, typeof(UnityShaderShadowGlobalBridge), true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, instanceType);
            il.Emit(method.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, method);
            il.Emit(OpCodes.Ret);
            return (Action<object>)dm.CreateDelegate(typeof(Action<object>));
        }

        static Func<object, object> BindCreateMatchingRt(Type rtType, PropertyInfo widthProp, PropertyInfo heightProp)
        {
            var createMethod = rtType.GetMethod("Create", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            var descProp = rtType.GetProperty("descriptor", BindingFlags.Public | BindingFlags.Instance);
            ConstructorInfo descCtor = descProp != null ? rtType.GetConstructor(new[] { descProp.PropertyType }) : null;
            var whdCtor = rtType.GetConstructor(new[] { typeof(int), typeof(int), typeof(int) });
            var getW = SrpReflection.BindGetter<int>(widthProp.DeclaringType, widthProp);
            var getH = SrpReflection.BindGetter<int>(heightProp.DeclaringType, heightProp);

            if (descCtor != null && descProp != null)
            {
                return src =>
                {
                    object rt;
                    if (rtType.IsInstanceOfType(src))
                        rt = descCtor.Invoke(new[] { descProp.GetValue(src, null) });
                    else if (whdCtor != null)
                        rt = whdCtor.Invoke(new object[] { getW(src), getH(src), 24 });
                    else
                        return null;
                    if (createMethod != null) createMethod.Invoke(rt, null);
                    return rt;
                };
            }

            if (whdCtor != null)
            {
                return src =>
                {
                    object rt = whdCtor.Invoke(new object[] { getW(src), getH(src), 24 });
                    if (createMethod != null) createMethod.Invoke(rt, null);
                    return rt;
                };
            }

            return null;
        }

        static readonly string[] MatFieldNames =
        {
            "m00", "m01", "m02", "m03",
            "m10", "m11", "m12", "m13",
            "m20", "m21", "m22", "m23",
            "m30", "m31", "m32", "m33"
        };

        static readonly string[] ShadowMatFieldNames =
        {
            "M00", "M01", "M02", "M03",
            "M10", "M11", "M12", "M13",
            "M20", "M21", "M22", "M23",
            "M30", "M31", "M32", "M33"
        };

        static Func<int, ShadowMatrix4x4[], int> CompileReadMatrixList(
            MethodInfo getMatListMethod,
            Type listMatType,
            Type matrixType,
            object scratchList)
        {
            var srcFields = new FieldInfo[16];
            for (int i = 0; i < 16; ++i)
            {
                srcFields[i] = matrixType.GetField(MatFieldNames[i], BindingFlags.Public | BindingFlags.Instance);
                if (srcFields[i] == null) return null;
            }
            var ctorTypes = new Type[16];
            for (int i = 0; i < 16; ++i) ctorTypes[i] = typeof(float);
            var shadowCtor = typeof(ShadowMatrix4x4).GetConstructor(ctorTypes);
            var clearMethod = listMatType.GetMethod("Clear", Type.EmptyTypes);
            var countProp = listMatType.GetProperty("Count");
            var itemProp = listMatType.GetProperty("Item");
            if (shadowCtor == null || clearMethod == null || countProp == null || itemProp == null) return null;

            var dm = new DynamicMethod(
                "Ugevr_ReadMatList",
                typeof(int),
                new[] { typeof(object), typeof(int), typeof(ShadowMatrix4x4[]) },
                typeof(UnityShaderShadowGlobalBridge),
                true);
            var il = dm.GetILGenerator();
            var listLocal = il.DeclareLocal(listMatType);
            var countLocal = il.DeclareLocal(typeof(int));
            var idxLocal = il.DeclareLocal(typeof(int));
            var matLocal = il.DeclareLocal(matrixType);
            var loopCheck = il.DefineLabel();
            var loopBody = il.DefineLabel();
            var notClamped = il.DefineLabel();

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, listMatType);
            il.Emit(OpCodes.Stloc, listLocal);

            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Callvirt, clearMethod);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, getMatListMethod);

            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Callvirt, countProp.GetGetMethod());
            il.Emit(OpCodes.Stloc, countLocal);

            // Clamp count to destination.Length
            il.Emit(OpCodes.Ldloc, countLocal);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ble_S, notClamped);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Stloc, countLocal);
            il.MarkLabel(notClamped);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, idxLocal);
            il.Emit(OpCodes.Br, loopCheck);

            il.MarkLabel(loopBody);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Callvirt, itemProp.GetGetMethod());
            il.Emit(OpCodes.Stloc, matLocal);

            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Ldelema, typeof(ShadowMatrix4x4));
            for (int f = 0; f < 16; ++f)
            {
                il.Emit(OpCodes.Ldloca, matLocal);
                il.Emit(OpCodes.Ldfld, srcFields[f]);
            }
            il.Emit(OpCodes.Newobj, shadowCtor);
            il.Emit(OpCodes.Stobj, typeof(ShadowMatrix4x4));

            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, idxLocal);

            il.MarkLabel(loopCheck);
            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Ldloc, countLocal);
            il.Emit(OpCodes.Blt, loopBody);

            il.Emit(OpCodes.Ldloc, countLocal);
            il.Emit(OpCodes.Ret);

            return (Func<int, ShadowMatrix4x4[], int>)dm.CreateDelegate(typeof(Func<int, ShadowMatrix4x4[], int>), scratchList);
        }

        static Action<int, ShadowMatrix4x4[], int> CompileWriteMatrixList(
            MethodInfo setMatListMethod,
            Type listMatType,
            Type matrixType,
            object scratchList)
        {
            var dstFields = new FieldInfo[16];
            var srcFields = new FieldInfo[16];
            for (int i = 0; i < 16; ++i)
            {
                dstFields[i] = matrixType.GetField(MatFieldNames[i], BindingFlags.Public | BindingFlags.Instance);
                srcFields[i] = typeof(ShadowMatrix4x4).GetField(ShadowMatFieldNames[i], BindingFlags.Public | BindingFlags.Instance);
                if (dstFields[i] == null || srcFields[i] == null) return null;
            }
            var clearMethod = listMatType.GetMethod("Clear", Type.EmptyTypes);
            var addMethod = listMatType.GetMethod("Add", new[] { matrixType });
            if (clearMethod == null || addMethod == null) return null;

            var dm = new DynamicMethod(
                "Ugevr_WriteMatList",
                typeof(void),
                new[] { typeof(object), typeof(int), typeof(ShadowMatrix4x4[]), typeof(int) },
                typeof(UnityShaderShadowGlobalBridge),
                true);
            var il = dm.GetILGenerator();
            var listLocal = il.DeclareLocal(listMatType);
            var idxLocal = il.DeclareLocal(typeof(int));
            var matLocal = il.DeclareLocal(matrixType);
            var srcRefLocal = il.DeclareLocal(typeof(ShadowMatrix4x4).MakeByRefType());
            var loopCheck = il.DefineLabel();
            var loopBody = il.DefineLabel();

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, listMatType);
            il.Emit(OpCodes.Stloc, listLocal);

            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Callvirt, clearMethod);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, idxLocal);
            il.Emit(OpCodes.Br, loopCheck);

            il.MarkLabel(loopBody);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Ldelema, typeof(ShadowMatrix4x4));
            il.Emit(OpCodes.Stloc, srcRefLocal);
            for (int f = 0; f < 16; ++f)
            {
                il.Emit(OpCodes.Ldloca, matLocal);
                il.Emit(OpCodes.Ldloc, srcRefLocal);
                il.Emit(OpCodes.Ldfld, srcFields[f]);
                il.Emit(OpCodes.Stfld, dstFields[f]);
            }
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Ldloc, matLocal);
            il.Emit(OpCodes.Callvirt, addMethod);

            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, idxLocal);

            il.MarkLabel(loopCheck);
            il.Emit(OpCodes.Ldloc, idxLocal);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Blt, loopBody);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, setMatListMethod);
            il.Emit(OpCodes.Ret);

            return (Action<int, ShadowMatrix4x4[], int>)dm.CreateDelegate(typeof(Action<int, ShadowMatrix4x4[], int>), scratchList);
        }
    }
}
