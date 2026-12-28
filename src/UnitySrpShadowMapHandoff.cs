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

        sealed class Snapshot
        {
            internal object Texture;
            internal int MatrixCount;
            internal readonly ShadowMatrix4x4[] Matrices = new ShadowMatrix4x4[MaxShadowMatrices];
            internal readonly ShadowVector4[] Vectors;
            internal Snapshot(int vectors) { Vectors = new ShadowVector4[vectors]; }
        }

        readonly Snapshot captured, prior;
        bool busy, releasePending, disposed;
        bool wroteTexture, wroteMatrices;
        int vectorsWritten;

        public bool IsReady
        {
            get
            {
                if (disposed || shadowMapPropId < 0) return false;
                try { return bridge.IsValid; }
                catch { return false; }
            }
        }

        public bool HasCapturedShadowMaps => !disposed && CapturedCascadeCount > 0;
        public bool HasBoundRightEye => !disposed && !busy && wroteTexture;
        public int CapturedCascadeCount { get; private set; }
        public long CaptureCount { get; private set; }
        public long BindCount { get; private set; }
        public long ReleaseCount { get; private set; }
        public long FaultCount { get; private set; }

        public UnitySrpShadowMapHandoff(ISrpShadowGlobalBridge bridge, SrpShadowPropertyProfile profile = null)
        {
            this.bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            profile = profile ?? SrpShadowPropertyProfile.Urp;
            bool valid = bridge.IsValid;
            shadowMapPropId = valid ? bridge.PropertyToId(profile.ShadowMapTextureProperty) : -1;
            matrixArrayPropId = valid && !string.IsNullOrEmpty(profile.ShadowMatrixArrayProperty)
                ? bridge.PropertyToId(profile.ShadowMatrixArrayProperty) : -1;
            vectorPropIds = new int[profile.ShadowVectorProperties.Length];
            captured = new Snapshot(vectorPropIds.Length);
            prior = new Snapshot(vectorPropIds.Length);
            for (int i = 0; i < vectorPropIds.Length; ++i)
                vectorPropIds[i] = valid ? bridge.PropertyToId(profile.ShadowVectorProperties[i]) : -1;
        }

        bool ReadGlobals(Snapshot snapshot, bool copyTexture)
        {
            var texture = bridge.GetGlobalTexture(shadowMapPropId);
            if (copyTexture && texture == null) return false;
            if (matrixArrayPropId >= 0 &&
                (!bridge.TryReadGlobalMatrixArray(matrixArrayPropId, snapshot.Matrices, out snapshot.MatrixCount) ||
                 snapshot.MatrixCount <= 0 || snapshot.MatrixCount > MaxShadowMatrices)) return false;
            for (int i = 0; i < vectorPropIds.Length; ++i)
                if (vectorPropIds[i] >= 0) snapshot.Vectors[i] = bridge.GetGlobalVector(vectorPropIds[i]);

            // The left atlas must survive the next draw. The original right-eye
            // binding is restored by reference and may legitimately be null.
            if (copyTexture) return bridge.CopyShadowTexture(texture, ref snapshot.Texture) && snapshot.Texture != null;
            snapshot.Texture = texture;
            return true;
        }

        public bool CaptureLeftEyeShadows(int cascadeCount)
        {
            if (busy || disposed) return false;
            if (wroteTexture) ReleaseCapturedShadows();
            busy = true;
            CapturedCascadeCount = 0;
            try
            {
                if (cascadeCount <= 0 || cascadeCount > StereoShadowCascadePlanner.MaxCascades ||
                    !IsReady || !ReadGlobals(captured, true) || releasePending) return false;
                CapturedCascadeCount = cascadeCount;
                ++CaptureCount;
                return true;
            }
            catch { ++FaultCount; return false; }
            finally { FinishOperation(); }
        }

        public bool BindCapturedShadowsForRightEye()
        {
            if (busy || !HasCapturedShadowMaps) return false;
            busy = true;
            try
            {
                if (!IsReady || releasePending) return false;
                if (wroteTexture) return true;
                if (!ReadGlobals(prior, false) || releasePending) return false;

                // Record intent before each setter. A setter can mutate, throw or
                // revoke this eye before it returns.
                wroteTexture = true;
                bridge.SetGlobalTexture(shadowMapPropId, captured.Texture);
                if (!releasePending && matrixArrayPropId >= 0)
                {
                    wroteMatrices = true;
                    bridge.SetGlobalMatrixArray(matrixArrayPropId, captured.Matrices, captured.MatrixCount);
                }
                for (int i = 0; !releasePending && i < vectorPropIds.Length; ++i)
                {
                    if (vectorPropIds[i] < 0) continue;
                    vectorsWritten = i + 1;
                    bridge.SetGlobalVector(vectorPropIds[i], captured.Vectors[i]);
                }
                if (releasePending) return false;
                ++BindCount;
                return true;
            }
            catch
            {
                ++FaultCount;
                RestoreGlobals();
                return false;
            }
            finally { FinishOperation(); }
        }

        void FinishOperation()
        {
            busy = false;
            if (releasePending) ReleaseCapturedShadows();
        }

        public void ReleaseCapturedShadows()
        {
            if (busy) { releasePending = true; return; }
            busy = true;
            try
            {
                if (CapturedCascadeCount > 0) ++ReleaseCount;
                CapturedCascadeCount = 0;
                RestoreGlobals();
                if (disposed && captured.Texture != null)
                {
                    try { bridge.ReleaseShadowTexture(ref captured.Texture); }
                    catch { ++FaultCount; }
                    captured.Texture = null;
                }
            }
            finally { busy = releasePending = false; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ReleaseCapturedShadows();
        }

        void RestoreGlobals()
        {
            for (int i = vectorsWritten - 1; i >= 0; --i)
            {
                if (vectorPropIds[i] < 0) continue;
                try { bridge.SetGlobalVector(vectorPropIds[i], prior.Vectors[i]); }
                catch { ++FaultCount; }
            }
            if (wroteMatrices)
            {
                try { bridge.SetGlobalMatrixArray(matrixArrayPropId, prior.Matrices, prior.MatrixCount); }
                catch { ++FaultCount; }
            }
            if (wroteTexture)
            {
                try { bridge.SetGlobalTexture(shadowMapPropId, prior.Texture); }
                catch { ++FaultCount; }
            }
            vectorsWritten = 0;
            wroteTexture = wroteMatrices = false;
            prior.Texture = null;
        }
    }

    // Resolve Unity's overloads once. Only struct conversion needs generated code.
    public sealed class UnityShaderShadowGlobalBridge : ISrpShadowGlobalBridge
    {
        Func<string, int> propertyToId;
        Func<int, object> getGlobalTexture;
        Action<int, object> setGlobalTexture;
        Func<int, ShadowVector4> getGlobalVector;
        Action<int, ShadowVector4> setGlobalVector;
        Func<int, ShadowMatrix4x4[], int> readMatrixArray;
        Action<int, ShadowMatrix4x4[], int> writeMatrixArray;
        Action<object, object> copyTexture;
        Func<object, int> getTexWidth, getTexHeight;
        Func<object, object> createMatchingRt;
        Action<object> releaseRt;
        readonly bool valid;

        object cachedTarget;
        int cachedTargetWidth;
        int cachedTargetHeight;

        public bool IsValid => valid;

        public static UnityShaderShadowGlobalBridge CreateForUnity()
        {
            Type Unity(string name) => SrpReflection.UnityType("UnityEngine." + name, typeof(Camera).Assembly);
            return new UnityShaderShadowGlobalBridge(Unity("Shader"), Unity("Graphics"), Unity("RenderTexture"),
                Unity("Texture"), Unity("Matrix4x4"), Unity("Vector4"));
        }

        public UnityShaderShadowGlobalBridge(Type shaderType, Type graphicsType, Type renderTextureType,
            Type textureType, Type matrixType, Type vectorType)
        {
            if (shaderType == null || graphicsType == null || renderTextureType == null ||
                textureType == null || matrixType == null || vectorType == null) return;
            try
            {
                typeof(UnityShaderShadowGlobalBridge).GetMethod(nameof(Bind), BindingFlags.NonPublic | BindingFlags.Instance)
                    .MakeGenericMethod(textureType, renderTextureType, matrixType, vectorType)
                    .Invoke(this, new object[] { shaderType, graphicsType });
                valid = createMatchingRt != null;
            }
            catch { valid = false; }
        }

        void Bind<TTexture, TTarget, TMatrix, TVector>(Type shader, Type graphics)
            where TTexture : class where TTarget : TTexture where TMatrix : struct where TVector : struct
        {
            propertyToId = SrpReflection.BindStatic<Func<string, int>>(shader, "PropertyToID");
            var get = SrpReflection.BindStatic<Func<int, TTexture>>(shader, "GetGlobalTexture");
            var set = SrpReflection.BindStatic<Action<int, TTexture>>(shader, "SetGlobalTexture");
            var copy = SrpReflection.BindStatic<Action<TTexture, TTexture>>(graphics, "CopyTexture");
            getGlobalTexture = id => get(id);
            setGlobalTexture = (id, texture) => set(id, (TTexture)texture);
            copyTexture = (source, target) => copy((TTexture)source, (TTexture)target);
            getTexWidth = SrpReflection.BindGetter<int>(typeof(TTexture), typeof(TTexture).GetProperty("width"));
            getTexHeight = SrpReflection.BindGetter<int>(typeof(TTexture), typeof(TTexture).GetProperty("height"));
            var release = (Action<TTarget>)Delegate.CreateDelegate(typeof(Action<TTarget>),
                typeof(TTarget).GetMethod("Release", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null));
            releaseRt = target => release((TTarget)target);
            createMatchingRt = BindCreateMatchingRt(typeof(TTarget));

            var getVector = SrpReflection.BindStatic<Func<int, TVector>>(shader, "GetGlobalVector");
            var setVector = SrpReflection.BindStatic<Action<int, TVector>>(shader, "SetGlobalVector");
            var components = new[] { "x", "y", "z", "w" };
            var readVector = ReadFields<TVector, ShadowVector4>(components);
            var writeVector = WriteFields<ShadowVector4, TVector>(components);
            getGlobalVector = id => readVector(getVector(id));
            setGlobalVector = (id, vector) => setVector(id, writeVector(vector));

            var getMatrices = SrpReflection.BindStatic<Action<int, List<TMatrix>>>(shader, "GetGlobalMatrixArray");
            var setMatrices = SrpReflection.BindStatic<Action<int, List<TMatrix>>>(shader, "SetGlobalMatrixArray");
            var fields = new[] { "m00", "m01", "m02", "m03", "m10", "m11", "m12", "m13",
                                 "m20", "m21", "m22", "m23", "m30", "m31", "m32", "m33" };
            var read = ReadFields<TMatrix, ShadowMatrix4x4>(fields);
            var write = WriteFields<ShadowMatrix4x4, TMatrix>(fields);
            var scratch = new List<TMatrix>(UnitySrpShadowMapHandoff.MaxShadowMatrices);
            readMatrixArray = (id, destination) =>
            {
                scratch.Clear();
                getMatrices(id, scratch);
                // An incomplete snapshot cannot restore the original shader globals.
                if (scratch.Count > destination.Length) return 0;
                for (int i = 0; i < scratch.Count; ++i) destination[i] = read(scratch[i]);
                return scratch.Count;
            };
            writeMatrixArray = (id, source, count) =>
            {
                scratch.Clear();
                for (int i = 0; i < count; ++i) scratch.Add(write(source[i]));
                setMatrices(id, scratch);
            };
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

        Func<object, object> BindCreateMatchingRt(Type type)
        {
            var create = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            var descriptor = type.GetProperty("descriptor", BindingFlags.Public | BindingFlags.Instance);
            var fromDescriptor = descriptor == null ? null : type.GetConstructor(new[] { descriptor.PropertyType });
            var fromSize = type.GetConstructor(new[] { typeof(int), typeof(int), typeof(int) });
            if (fromDescriptor == null && fromSize == null) return null;
            return source =>
            {
                var target = fromDescriptor != null && type.IsInstanceOfType(source)
                    ? fromDescriptor.Invoke(new[] { descriptor.GetValue(source, null) })
                    : fromSize?.Invoke(new object[] { getTexWidth(source), getTexHeight(source), 24 });
                if (target == null || create == null) return target;
                try
                {
                    if (!(create.Invoke(target, null) is bool created) || created) return target;
                }
                catch { releaseRt(target); throw; }
                releaseRt(target);
                return null;
            };
        }

        // Unity matrices are stored column-first. Map by field name in the order
        // of the immutable shadow value's constructor, never by memory layout.
        static FieldInfo FloatField(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field?.FieldType != typeof(float)) throw new MissingFieldException(type.FullName, name);
            return field;
        }

        static Func<T, TValue> ReadFields<T, TValue>(string[] fields)
        {
            var method = new DynamicMethod("Read" + typeof(TValue).Name, typeof(TValue), new[] { typeof(T) },
                typeof(UnityShaderShadowGlobalBridge), true);
            var il = method.GetILGenerator();
            var parameters = new Type[fields.Length];
            for (int i = 0; i < fields.Length; ++i)
            {
                parameters[i] = typeof(float);
                il.Emit(OpCodes.Ldarga_S, (byte)0);
                il.Emit(OpCodes.Ldfld, FloatField(typeof(T), fields[i]));
            }
            il.Emit(OpCodes.Newobj, typeof(TValue).GetConstructor(parameters));
            il.Emit(OpCodes.Ret);
            return (Func<T, TValue>)method.CreateDelegate(typeof(Func<T, TValue>));
        }

        static Func<TValue, T> WriteFields<TValue, T>(string[] fields)
        {
            var method = new DynamicMethod("Write" + typeof(TValue).Name, typeof(T), new[] { typeof(TValue) },
                typeof(UnityShaderShadowGlobalBridge), true);
            var il = method.GetILGenerator();
            var result = il.DeclareLocal(typeof(T));
            foreach (string name in fields)
            {
                var destination = FloatField(typeof(T), name);
                if (destination.IsInitOnly) throw new InvalidOperationException("Read-only shadow field " + name);
                il.Emit(OpCodes.Ldloca, result);
                il.Emit(OpCodes.Ldarga_S, (byte)0);
                il.Emit(OpCodes.Ldfld, FloatField(typeof(TValue), name.ToUpperInvariant()));
                il.Emit(OpCodes.Stfld, destination);
            }
            il.Emit(OpCodes.Ldloc, result);
            il.Emit(OpCodes.Ret);
            return (Func<TValue, T>)method.CreateDelegate(typeof(Func<TValue, T>));
        }
    }
}
