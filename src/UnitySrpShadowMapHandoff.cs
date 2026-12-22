using System;
using System.Collections.Generic;
using System.Reflection;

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

        public bool IsReady => !disposed && bridge != null && bridge.IsValid && shadowMapPropId >= 0;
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
            if (!IsReady || cascadeCount <= 0 || cascadeCount > StereoShadowCascadePlanner.MaxCascades)
            {
                hasCapturedShadowMaps = false;
                capturedCascadeCount = 0;
                return false;
            }

            if (hasBoundRightEye || hasPriorSnapshot)
                ReleaseCapturedShadows();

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
}
