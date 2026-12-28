using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Ugevr
{
    public readonly struct BuiltInShadowReuseConfig
    {
        public const string EnvEnable = "UGEVR_BUILTIN_SHADOW_REUSE";

        public readonly bool Enabled;
        public readonly bool InvalidEnvironmentValue;

        public BuiltInShadowReuseConfig(bool enabled, bool invalidEnvironmentValue = false)
        {
            Enabled = enabled && !invalidEnvironmentValue;
            InvalidEnvironmentValue = invalidEnvironmentValue;
        }

        public static BuiltInShadowReuseConfig Disabled => default(BuiltInShadowReuseConfig);

        // Opt-in and strictly fail-closed: unset/empty falls back to config (default false),
        // "1" enables, "0" disables, and any unrecognized value fails closed to false.
        public static BuiltInShadowReuseConfig Resolve(bool configEnabled, Func<string, string> getEnv = null)
        {
            string raw = RuntimeSettings.Read(EnvEnable, getEnv);
            if (string.IsNullOrEmpty(raw))
                return new BuiltInShadowReuseConfig(configEnabled, false);

            string trimmed = raw.Trim();
            if (trimmed == "1")
                return new BuiltInShadowReuseConfig(true, false);
            if (trimmed == "0")
                return new BuiltInShadowReuseConfig(false, false);

            return new BuiltInShadowReuseConfig(false, true);
        }
    }

    public enum BuiltInShadowReuseAction
    {
        Disabled = 0,
        CaptureEye0 = 1,
        ReuseEye1 = 2,
        FallbackPerEye = 3
    }

    public readonly struct BuiltInShadowFingerprint : IEquatable<BuiltInShadowFingerprint>
    {
        const ulong FnvOffsetBasis = 14695981039346656037UL;
        const ulong FnvPrime = 1099511628211UL;

        public readonly int FrameCount;
        public readonly int CameraCullingMask;
        public readonly int LightInstanceId;
        public readonly int CascadeCount;
        public readonly float ShadowDistance;
        public readonly ulong Hash;

        public bool IsValid => Hash != 0UL && LightInstanceId != 0 && CascadeCount > 0 && ShadowDistance > 0f;

        public BuiltInShadowFingerprint(
            int frameCount,
            int cameraCullingMask,
            int lightInstanceId,
            int cascadeCount,
            float shadowDistance,
            ulong hash)
        {
            FrameCount = frameCount;
            CameraCullingMask = cameraCullingMask;
            LightInstanceId = lightInstanceId;
            CascadeCount = cascadeCount;
            ShadowDistance = shadowDistance;
            Hash = hash;
        }

        public static BuiltInShadowFingerprint Compute(
            Camera camera,
            Light light,
            int frameCount,
            int cascadeCount,
            float shadowDistance,
            double[] cascadeSplits)
        {
            if (camera == null || light == null || cascadeCount <= 0 || cascadeCount > StereoShadowCascadePlanner.MaxCascades ||
                !IsFinite(shadowDistance) || shadowDistance <= 0f)
                return default(BuiltInShadowFingerprint);

            Transform tr = light.transform;
            if (tr == null) return default(BuiltInShadowFingerprint);

            Vector3 pos = tr.position;
            Quaternion rot = tr.rotation;
            float bias = light.shadowBias;
            float normalBias = light.shadowNormalBias;
            float nearPlane = light.shadowNearPlane;
            float strength = light.shadowStrength;
            float intensity = light.intensity;

            if (!IsFinite(pos.x) || !IsFinite(pos.y) || !IsFinite(pos.z) ||
                !IsFinite(rot.x) || !IsFinite(rot.y) || !IsFinite(rot.z) || !IsFinite(rot.w) ||
                !IsFinite(bias) || !IsFinite(normalBias) || !IsFinite(nearPlane) ||
                !IsFinite(strength) || !IsFinite(intensity))
                return default(BuiltInShadowFingerprint);

            int lightId = light.GetInstanceID();
            if (lightId == 0) return default(BuiltInShadowFingerprint);

            int cameraMask = camera.cullingMask;
            int lightMask = light.cullingMask;
            int shadowsMode = (int)light.shadows;
            int lightRes = (int)light.shadowResolution;
            int customRes = light.shadowCustomResolution;
            int qualityShadows = (int)QualitySettings.shadows;
            int qualityRes = (int)QualitySettings.shadowResolution;
            int qualityProj = (int)QualitySettings.shadowProjection;
            int renderPath = (int)camera.actualRenderingPath;

            ulong hash = FnvOffsetBasis;
            hash = MixUInt(hash, (uint)lightId);
            hash = MixFloat(hash, pos.x);
            hash = MixFloat(hash, pos.y);
            hash = MixFloat(hash, pos.z);
            hash = MixFloat(hash, rot.x);
            hash = MixFloat(hash, rot.y);
            hash = MixFloat(hash, rot.z);
            hash = MixFloat(hash, rot.w);
            hash = MixFloat(hash, bias);
            hash = MixFloat(hash, normalBias);
            hash = MixFloat(hash, nearPlane);
            hash = MixFloat(hash, strength);
            hash = MixFloat(hash, intensity);
            hash = MixUInt(hash, (uint)shadowsMode);
            hash = MixUInt(hash, (uint)lightMask);
            hash = MixUInt(hash, (uint)lightRes);
            hash = MixUInt(hash, (uint)customRes);
            hash = MixUInt(hash, (uint)cascadeCount);
            hash = MixFloat(hash, shadowDistance);
            hash = MixUInt(hash, (uint)qualityShadows);
            hash = MixUInt(hash, (uint)qualityRes);
            hash = MixUInt(hash, (uint)qualityProj);
            hash = MixUInt(hash, (uint)cameraMask);
            hash = MixUInt(hash, (uint)renderPath);

            if (cascadeSplits != null)
            {
                int splitCount = cascadeCount < cascadeSplits.Length ? cascadeCount : cascadeSplits.Length;
                for (int i = 0; i < splitCount; ++i)
                {
                    float s = (float)cascadeSplits[i];
                    if (!IsFinite(s)) return default(BuiltInShadowFingerprint);
                    hash = MixFloat(hash, s);
                }
            }

            if (hash == 0UL) hash = 1UL;
            return new BuiltInShadowFingerprint(frameCount, cameraMask, lightId, cascadeCount, shadowDistance, hash);
        }

        public bool Equals(BuiltInShadowFingerprint other)
        {
            return FrameCount == other.FrameCount &&
                   CameraCullingMask == other.CameraCullingMask &&
                   LightInstanceId == other.LightInstanceId &&
                   CascadeCount == other.CascadeCount &&
                   ShadowDistance == other.ShadowDistance &&
                   Hash == other.Hash;
        }

        public override bool Equals(object obj)
        {
            return obj is BuiltInShadowFingerprint other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = FrameCount * 397 ^ CameraCullingMask;
                h = (h * 397) ^ LightInstanceId;
                h = (h * 397) ^ CascadeCount;
                h = (h * 397) ^ ShadowDistance.GetHashCode();
                return (h * 397) ^ Hash.GetHashCode();
            }
        }

        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        static unsafe ulong MixFloat(ulong hash, float value)
        {
            if (value == 0f) value = 0f;
            uint bits = *(uint*)&value;
            return MixUInt(hash, bits);
        }

        static ulong MixUInt(ulong hash, uint value)
        {
            hash ^= (value & 0xFFu);
            hash *= FnvPrime;
            hash ^= ((value >> 8) & 0xFFu);
            hash *= FnvPrime;
            hash ^= ((value >> 16) & 0xFFu);
            hash *= FnvPrime;
            hash ^= ((value >> 24) & 0xFFu);
            hash *= FnvPrime;
            return hash;
        }
    }

    public readonly struct BuiltInShadowSourceAttachment
    {
        public readonly int Width;
        public readonly int Height;
        public readonly RenderTextureFormat Format;
        public readonly int SampleCount;
        public readonly long PairId;
        public readonly int LightInstanceId;
        public readonly bool CopySucceeded;

        public BuiltInShadowSourceAttachment(
            int width,
            int height,
            RenderTextureFormat format,
            int sampleCount,
            long pairId,
            int lightInstanceId,
            bool copySucceeded)
        {
            Width = width;
            Height = height;
            Format = format;
            SampleCount = sampleCount;
            PairId = pairId;
            LightInstanceId = lightInstanceId;
            CopySucceeded = copySucceeded;
        }
    }

    // Engine/GPU shadow capture & generation-only Eye 1 suppression contract.
    // Implementations MUST NOT set light.shadows = LightShadows.None on Eye 1
    // (which strips SHADOWS_SCREEN/SHADOWS_DEPTH and renders Eye 1 unshadowed).
    public interface IBuiltInShadowBackend : IDisposable
    {
        bool IsReady { get; }
        bool BeginEye0Capture(Camera camera, Light light, long pairId, int cascadeCount, StereoShadowCascade[] plannedCascades, out string failReason);
        bool VerifyAndCommitEye0Capture(Camera camera, Light light, long pairId, int cascadeCount, StereoShadowCascade[] plannedCascades, out string failReason);
        void EndEye0Capture(Light light);
        bool BeginEye1Reuse(Camera camera, Light light, long pairId, out string failReason);
        bool VerifyEye1Reuse(Camera camera, Light light, long pairId, out string failReason);
        void EndEye1Reuse(Light light);
        void InvalidateCapture();
    }

    // Documented Built-in pipeline backend (Unity 2017.4 through Unity 6):
    // - Eye 0 requires a verified screen-space shadow path and verified source-attachment
    //   compatibility (dimensions, format, sample count, and pair/light-bound copy completion).
    //   When source attachment compatibility cannot be verified, it fails closed rather than
    //   trusting a SetGlobalTexture sentinel as CopyTexture proof.
    // - Eye 0 also probes LightEvent.BeforeScreenspaceMask and LightEvent.AfterScreenspaceMask
    //   non-destructively so paths that skip screen-space shadow collection never suppress Eye 1.
    // - Eye 1 snapshots layerShadowCullDistances immediately before mutation (conditionally
    //   restoring only if unmodified by game callbacks), proves both replacement events ran,
    //   and restores all mutated shadow globals (_ShadowMapTexture, cascade matrices/spheres/radii).
    public sealed class UnityBuiltInShadowBackend : IBuiltInShadowBackend
    {
        public const string CapturedShadowMapProperty = "_UgevrBuiltInCapturedShadowMap";
        public const string BeforeMaskSentinelProperty = "_UgevrBuiltInBeforeMaskSentinel";
        public const string AfterMaskSentinelProperty = "_UgevrBuiltInAfterMaskSentinel";
        public const string ShadowMapTextureProperty = "_ShadowMapTexture";
        public const string WorldToShadowProperty = "unity_WorldToShadow";
        public const string ShadowSplitSpheresProperty = "unity_ShadowSplitSpheres";
        public const string ShadowSplitSqRadiiProperty = "unity_ShadowSplitSqRadii";
        public const int MinSuppressedShadowResolution = 64;
        public const float SuppressedLayerShadowDistance = 1e-5f;

        static readonly float[] SuppressedLayerCullDistances = CreateSuppressedDistances();

        readonly int capturedShadowMapPropId;
        readonly int beforeMaskSentinelPropId;
        readonly int afterMaskSentinelPropId;
        readonly int shadowMapTexturePropId;
        readonly int worldToShadowPropId;
        readonly int shadowSplitSpheresPropId;
        readonly int shadowSplitSqRadiiPropId;

        readonly Func<Light, float[]> getLayerShadowCullDistances;
        readonly Action<Light, float[]> setLayerShadowCullDistances;
        readonly Func<Camera, Light, RenderTexture, long, BuiltInShadowSourceAttachment> verifySourceAttachment;

        readonly List<Matrix4x4> matrixScratch = new List<Matrix4x4>(4);
        readonly List<Vector4> sphereScratch = new List<Vector4>(4);
        readonly Matrix4x4[] capturedMatrices = new Matrix4x4[4];
        readonly Vector4[] capturedSpheres = new Vector4[4];
        Vector4 capturedSplitSqRadii;

        // Preallocated buffers for Eye 1 global restoration and per-eye layer cull snapshot (0 B steady-state).
        readonly Matrix4x4[] priorEye1Matrices = new Matrix4x4[4];
        readonly Vector4[] priorEye1Spheres = new Vector4[4];
        Vector4 priorEye1SplitSqRadii;
        Texture priorEye1ShadowMapTexture;
        bool hasPriorEye1Matrices;
        bool hasPriorEye1Spheres;
        readonly float[] savedLayerCullDistances = new float[32];

        CommandBuffer eye0CaptureCmd;
        CommandBuffer eye0BeforeMaskProbeCmd;
        CommandBuffer eye0AfterMaskProbeCmd;
        CommandBuffer eye1RebindCmd;
        CommandBuffer eye1CleanupCmd;
        RenderTexture capturedShadowMap;
        int capturedResolution;

        bool eye0Attached;
        bool eye0BeforeMaskAttached;
        bool eye0AfterMaskAttached;
        bool eye0SentinelsWritten;
        Texture priorSentinelTexture;
        Vector4 priorBeforeMaskSentinel;
        Vector4 priorAfterMaskSentinel;

        bool hasCaptured;
        long capturedPairId;
        int capturedLightId;
        int capturedCascadeCount;

        bool eye1RebindAttached;
        bool eye1CleanupAttached;
        bool eye1SentinelsWritten;
        bool eye1CustomResolutionMutated;
        int savedCustomResolution;
        bool eye1LayerCullMutated;
        bool disposed;

        public bool IsReady => !disposed && capturedShadowMapPropId != 0 && beforeMaskSentinelPropId != 0 &&
            afterMaskSentinelPropId != 0 && shadowMapTexturePropId != 0 &&
            worldToShadowPropId != 0 && shadowSplitSpheresPropId != 0 && shadowSplitSqRadiiPropId != 0;

        public bool HasLayerCullSuppression => getLayerShadowCullDistances != null && setLayerShadowCullDistances != null;
        public bool HasSourceAttachmentVerifier => verifySourceAttachment != null;
        public bool HasCapturedSnapshot => !disposed && hasCaptured && capturedShadowMap != null && capturedShadowMap.IsCreated();
        public RenderTexture CapturedShadowMap => capturedShadowMap;
        public bool Eye0CommandAttached => eye0Attached || eye0BeforeMaskAttached || eye0AfterMaskAttached;
        public bool Eye1CommandsAttached => eye1RebindAttached || eye1CleanupAttached;

        public UnityBuiltInShadowBackend()
            : this(null, null, null, true)
        {
        }

        internal UnityBuiltInShadowBackend(
            Func<Light, float[]> customGetLayerCullDistances,
            Action<Light, float[]> customSetLayerCullDistances,
            Func<Camera, Light, RenderTexture, long, BuiltInShadowSourceAttachment> customVerifySourceAttachment = null,
            bool allowReflectionFallback = true)
        {
            capturedShadowMapPropId = Shader.PropertyToID(CapturedShadowMapProperty);
            beforeMaskSentinelPropId = Shader.PropertyToID(BeforeMaskSentinelProperty);
            afterMaskSentinelPropId = Shader.PropertyToID(AfterMaskSentinelProperty);
            shadowMapTexturePropId = Shader.PropertyToID(ShadowMapTextureProperty);
            worldToShadowPropId = Shader.PropertyToID(WorldToShadowProperty);
            shadowSplitSpheresPropId = Shader.PropertyToID(ShadowSplitSpheresProperty);
            shadowSplitSqRadiiPropId = Shader.PropertyToID(ShadowSplitSqRadiiProperty);
            verifySourceAttachment = customVerifySourceAttachment;

            if (customGetLayerCullDistances != null && customSetLayerCullDistances != null)
            {
                getLayerShadowCullDistances = customGetLayerCullDistances;
                setLayerShadowCullDistances = customSetLayerCullDistances;
            }
            else if (allowReflectionFallback)
            {
                BindLayerShadowCullDistances(out getLayerShadowCullDistances, out setLayerShadowCullDistances);
            }
        }

        static float[] CreateSuppressedDistances()
        {
            var distances = new float[32];
            for (int i = 0; i < distances.Length; ++i)
                distances[i] = SuppressedLayerShadowDistance;
            return distances;
        }

        static void BindLayerShadowCullDistances(out Func<Light, float[]> getter, out Action<Light, float[]> setter)
        {
            getter = null;
            setter = null;
            try
            {
                var prop = typeof(Light).GetProperty("layerShadowCullDistances", BindingFlags.Instance | BindingFlags.Public);
                if (prop == null || prop.PropertyType != typeof(float[]) || !prop.CanRead || !prop.CanWrite)
                    return;
                var getMethod = prop.GetGetMethod(false);
                var setMethod = prop.GetSetMethod(false);
                if (getMethod == null || setMethod == null)
                    return;
                getter = (Func<Light, float[]>)Delegate.CreateDelegate(typeof(Func<Light, float[]>), getMethod);
                setter = (Action<Light, float[]>)Delegate.CreateDelegate(typeof(Action<Light, float[]>), setMethod);
            }
            catch
            {
                getter = null;
                setter = null;
            }
        }

        static bool IsValidPowerOfTwoResolution(int resolution)
        {
            return resolution >= MinSuppressedShadowResolution &&
                   resolution <= 8192 &&
                   (resolution & (resolution - 1)) == 0;
        }

        bool EnsureCapturedShadowMap(int resolution)
        {
            if (capturedShadowMap != null && capturedResolution == resolution && capturedShadowMap.IsCreated())
                return true;

            ReleaseCapturedShadowMap();
            var rt = new RenderTexture(resolution, resolution, 16, RenderTextureFormat.Shadowmap)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!rt.Create() || !rt.IsCreated())
            {
                rt.Release();
                UnityEngine.Object.Destroy(rt);
                return false;
            }
            capturedShadowMap = rt;
            capturedResolution = resolution;
            return true;
        }

        void ReleaseCapturedShadowMap()
        {
            if (capturedShadowMap != null)
            {
                try { capturedShadowMap.Release(); } catch { }
                try { UnityEngine.Object.Destroy(capturedShadowMap); } catch { }
                capturedShadowMap = null;
            }
            capturedResolution = 0;
        }

        static bool IsScreenspaceMaskCompatiblePath(Camera camera, int cascadeCount)
        {
            if (camera == null) return false;
            var path = camera.actualRenderingPath;
            if (path == RenderingPath.DeferredShading) return true;
            if (path == RenderingPath.Forward && cascadeCount >= 2) return true;
            return false;
        }

        static Vector4 MakeSentinel(long pairId, int lightId, int phase)
        {
            // Encode pairId across x/y (exact 24-bit integer chunks in float) + lightId + phase.
            float pairLo = (float)(pairId & 0xFFFFFL);
            float pairHi = (float)((pairId >> 20) & 0xFFFFFL);
            return new Vector4 { x = pairLo, y = pairHi, z = (float)lightId, w = (float)phase };
        }

        static bool SentinelMatches(Vector4 observed, Vector4 expected)
        {
            return observed.x == expected.x && observed.y == expected.y &&
                   observed.z == expected.z && observed.w == expected.w;
        }

        static bool ArraysEqual32(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != 32 || b.Length != 32) return false;
            for (int i = 0; i < 32; ++i)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        public bool BeginEye0Capture(
            Camera camera,
            Light light,
            long pairId,
            int cascadeCount,
            StereoShadowCascade[] plannedCascades,
            out string failReason)
        {
            failReason = null;
            InvalidateCapture();

            if (!IsReady || camera == null || light == null || light.shadows == LightShadows.None || pairId <= 0)
            {
                failReason = "backend_not_ready";
                return false;
            }

            if (!IsScreenspaceMaskCompatiblePath(camera, cascadeCount))
            {
                failReason = "screenspace_mask_path_incompatible";
                return false;
            }

            if (!SystemInfo.supportsShadows || (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0)
            {
                failReason = "shadow_copy_unsupported";
                return false;
            }

            // Refuse reuse when actual source shadowmap attachment compatibility cannot be verified.
            if (verifySourceAttachment == null)
            {
                failReason = "source_attachment_unverified";
                return false;
            }

            // Generation-only Eye 1 suppression requires layerShadowCullDistances (Unity 2019.1+)
            // so light.shadows stays intact and SHADOWS_SCREEN / CollectShadows remain enabled.
            if (!HasLayerCullSuppression)
            {
                failReason = "generation_only_suppression_unavailable";
                return false;
            }

            // Require an explicit power-of-two shadowCustomResolution so CopyTexture matches
            // Unity's internal shadowmap RT dimensions without guessing engine heuristics.
            int res = light.shadowCustomResolution;
            if (!IsValidPowerOfTwoResolution(res))
            {
                failReason = "shadow_map_resolution_unknown";
                return false;
            }

            if (!EnsureCapturedShadowMap(res))
            {
                failReason = "shadow_map_target_creation_failed";
                return false;
            }

            var currentCullDistances = getLayerShadowCullDistances(light);
            if (currentCullDistances == null || currentCullDistances.Length != 32)
            {
                failReason = "layer_shadow_cull_distances_unavailable";
                return false;
            }

            if (eye0CaptureCmd == null)
                eye0CaptureCmd = new CommandBuffer { name = "UGEVR BuiltIn Shadow Capture" };
            if (eye0BeforeMaskProbeCmd == null)
                eye0BeforeMaskProbeCmd = new CommandBuffer { name = "UGEVR BuiltIn Shadow Mask Probe Before" };
            if (eye0AfterMaskProbeCmd == null)
                eye0AfterMaskProbeCmd = new CommandBuffer { name = "UGEVR BuiltIn Shadow Mask Probe After" };

            int lightId = light.GetInstanceID();
            try
            {
                eye0CaptureCmd.Clear();
                eye0CaptureCmd.CopyTexture(
                    new RenderTargetIdentifier(BuiltinRenderTextureType.CurrentActive),
                    new RenderTargetIdentifier(capturedShadowMap));
                eye0CaptureCmd.SetGlobalTexture(
                    capturedShadowMapPropId,
                    new RenderTargetIdentifier(capturedShadowMap));

                eye0BeforeMaskProbeCmd.Clear();
                eye0BeforeMaskProbeCmd.SetGlobalVector(beforeMaskSentinelPropId, MakeSentinel(pairId, lightId, 1));

                eye0AfterMaskProbeCmd.Clear();
                eye0AfterMaskProbeCmd.SetGlobalVector(afterMaskSentinelPropId, MakeSentinel(pairId, lightId, 2));

                priorSentinelTexture = Shader.GetGlobalTexture(capturedShadowMapPropId);
                priorBeforeMaskSentinel = Shader.GetGlobalVector(beforeMaskSentinelPropId);
                priorAfterMaskSentinel = Shader.GetGlobalVector(afterMaskSentinelPropId);
                eye0SentinelsWritten = true;
                Shader.SetGlobalTexture(capturedShadowMapPropId, null);
                Shader.SetGlobalVector(beforeMaskSentinelPropId, Vector4.zero);
                Shader.SetGlobalVector(afterMaskSentinelPropId, Vector4.zero);

                eye0Attached = true;
                light.AddCommandBuffer(LightEvent.AfterShadowMap, eye0CaptureCmd);
                eye0BeforeMaskAttached = true;
                light.AddCommandBuffer(LightEvent.BeforeScreenspaceMask, eye0BeforeMaskProbeCmd);
                eye0AfterMaskAttached = true;
                light.AddCommandBuffer(LightEvent.AfterScreenspaceMask, eye0AfterMaskProbeCmd);
                return true;
            }
            catch
            {
                EndEye0Capture(light);
                failReason = "eye0_command_attach_failed";
                return false;
            }
        }

        public bool VerifyAndCommitEye0Capture(
            Camera camera,
            Light light,
            long pairId,
            int cascadeCount,
            StereoShadowCascade[] plannedCascades,
            out string failReason)
        {
            failReason = null;
            hasCaptured = false;

            if (!IsReady || camera == null || light == null || light.shadows == LightShadows.None || pairId <= 0)
            {
                failReason = "eye0_invalid_state";
                return false;
            }

            if (capturedShadowMap == null || !capturedShadowMap.IsCreated())
            {
                failReason = "eye0_shadow_map_lost";
                return false;
            }

            if (verifySourceAttachment == null)
            {
                failReason = "source_attachment_unverified";
                return false;
            }

            // Verify LightEvent.AfterShadowMap executed during Eye 0 camera.Render().
            Texture observed = Shader.GetGlobalTexture(capturedShadowMapPropId);
            if (!ReferenceEquals(observed, capturedShadowMap))
            {
                failReason = "eye0_shadow_pass_not_executed";
                return false;
            }

            // Verify the actual source shadowmap attachment matched destination layout and CopyTexture succeeded
            // for this exact pair and light. Never treat SetGlobalTexture alone as CopyTexture proof.
            int lightId = light.GetInstanceID();
            var attachment = verifySourceAttachment(camera, light, capturedShadowMap, pairId);
            if (!attachment.CopySucceeded || attachment.PairId != pairId || attachment.LightInstanceId != lightId)
            {
                failReason = "shadow_copy_unverified";
                return false;
            }
            int dstSamples = capturedShadowMap.antiAliasing > 0 ? capturedShadowMap.antiAliasing : 1;
            if (attachment.Width != capturedShadowMap.width ||
                attachment.Height != capturedShadowMap.height ||
                attachment.Format != capturedShadowMap.format ||
                attachment.SampleCount != dstSamples)
            {
                failReason = "source_attachment_incompatible";
                return false;
            }

            // Verify Eye 0 executed both BeforeScreenspaceMask and AfterScreenspaceMask on this path
            // so we never suppress Eye 1 on a path that skips screen-space shadow collection.
            Vector4 observedBefore = Shader.GetGlobalVector(beforeMaskSentinelPropId);
            Vector4 observedAfter = Shader.GetGlobalVector(afterMaskSentinelPropId);
            if (!SentinelMatches(observedBefore, MakeSentinel(pairId, lightId, 1)) ||
                !SentinelMatches(observedAfter, MakeSentinel(pairId, lightId, 2)))
            {
                failReason = "eye0_screenspace_mask_not_executed";
                return false;
            }

            // Capture and validate Eye 0's directional cascade matrices (unity_WorldToShadow).
            matrixScratch.Clear();
            Shader.GetGlobalMatrixArray(worldToShadowPropId, matrixScratch);
            if (matrixScratch.Count < cascadeCount)
            {
                failReason = "shadow_matrices_unavailable";
                return false;
            }
            for (int c = 0; c < 4; ++c)
            {
                if (c < matrixScratch.Count)
                {
                    Matrix4x4 m = matrixScratch[c];
                    if (c < cascadeCount && !IsValidNonZeroMatrix(m))
                    {
                        failReason = "shadow_matrices_invalid";
                        return false;
                    }
                    capturedMatrices[c] = m;
                }
                else
                {
                    capturedMatrices[c] = default(Matrix4x4);
                }
            }

            // Capture and validate Eye 0's cascade split spheres against planned stereo union cascades.
            sphereScratch.Clear();
            Shader.GetGlobalVectorArray(shadowSplitSpheresPropId, sphereScratch);
            if (sphereScratch.Count < cascadeCount)
            {
                failReason = "shadow_spheres_unavailable";
                return false;
            }
            for (int c = 0; c < 4; ++c)
                capturedSpheres[c] = c < sphereScratch.Count ? sphereScratch[c] : Vector4.zero;

            if (!StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(
                    capturedSpheres, cascadeCount, radiusIsSquared: false, plannedCascades, cascadeCount))
            {
                failReason = "cascade_coverage_insufficient";
                return false;
            }

            Vector4 sqRadii = Shader.GetGlobalVector(shadowSplitSqRadiiPropId);
            if (!IsFinite(sqRadii.x) || !IsFinite(sqRadii.y) || !IsFinite(sqRadii.z) || !IsFinite(sqRadii.w))
            {
                failReason = "shadow_radii_invalid";
                return false;
            }
            capturedSplitSqRadii = sqRadii;

            hasCaptured = true;
            capturedPairId = pairId;
            capturedLightId = lightId;
            capturedCascadeCount = cascadeCount;
            return true;
        }

        public void EndEye0Capture(Light light)
        {
            if (eye0AfterMaskAttached)
            {
                eye0AfterMaskAttached = false;
                RemoveCommandBufferSafe(light, LightEvent.AfterScreenspaceMask, eye0AfterMaskProbeCmd);
            }
            if (eye0BeforeMaskAttached)
            {
                eye0BeforeMaskAttached = false;
                RemoveCommandBufferSafe(light, LightEvent.BeforeScreenspaceMask, eye0BeforeMaskProbeCmd);
            }
            if (eye0Attached)
            {
                eye0Attached = false;
                RemoveCommandBufferSafe(light, LightEvent.AfterShadowMap, eye0CaptureCmd);
            }

            if (eye0SentinelsWritten)
            {
                eye0SentinelsWritten = false;
                try { Shader.SetGlobalTexture(capturedShadowMapPropId, priorSentinelTexture); } catch { }
                try { Shader.SetGlobalVector(beforeMaskSentinelPropId, priorBeforeMaskSentinel); } catch { }
                try { Shader.SetGlobalVector(afterMaskSentinelPropId, priorAfterMaskSentinel); } catch { }
                priorSentinelTexture = null;
                priorBeforeMaskSentinel = Vector4.zero;
                priorAfterMaskSentinel = Vector4.zero;
            }
        }

        public bool BeginEye1Reuse(Camera camera, Light light, long pairId, out string failReason)
        {
            failReason = null;

            if (!HasCapturedSnapshot || camera == null || light == null || light.shadows == LightShadows.None)
            {
                failReason = "eye1_capture_unavailable";
                return false;
            }

            int lightId = light.GetInstanceID();
            if (pairId != capturedPairId || lightId != capturedLightId || capturedCascadeCount <= 0)
            {
                failReason = "eye1_light_mismatch";
                return false;
            }

            if (!IsScreenspaceMaskCompatiblePath(camera, capturedCascadeCount))
            {
                failReason = "screenspace_mask_path_incompatible";
                return false;
            }

            if (!HasLayerCullSuppression)
            {
                failReason = "generation_only_suppression_unavailable";
                return false;
            }

            // Snapshot current layerShadowCullDistances immediately before mutation so we never
            // revert runtime changes made by the game since an earlier frame.
            var currentDistances = getLayerShadowCullDistances(light);
            if (currentDistances == null || currentDistances.Length != 32)
            {
                failReason = "layer_shadow_cull_distances_unavailable";
                return false;
            }
            Array.Copy(currentDistances, savedLayerCullDistances, 32);

            // Snapshot prior global shadow state so AfterScreenspaceMask and EndEye1Reuse restore
            // every shadow global modified by the rebind buffer.
            priorEye1ShadowMapTexture = Shader.GetGlobalTexture(shadowMapTexturePropId);
            matrixScratch.Clear();
            Shader.GetGlobalMatrixArray(worldToShadowPropId, matrixScratch);
            hasPriorEye1Matrices = matrixScratch.Count > 0;
            for (int c = 0; c < 4; ++c)
                priorEye1Matrices[c] = c < matrixScratch.Count ? matrixScratch[c] : default(Matrix4x4);

            sphereScratch.Clear();
            Shader.GetGlobalVectorArray(shadowSplitSpheresPropId, sphereScratch);
            hasPriorEye1Spheres = sphereScratch.Count > 0;
            for (int c = 0; c < 4; ++c)
                priorEye1Spheres[c] = c < sphereScratch.Count ? sphereScratch[c] : Vector4.zero;

            priorEye1SplitSqRadii = Shader.GetGlobalVector(shadowSplitSqRadiiPropId);

            if (eye1RebindCmd == null)
                eye1RebindCmd = new CommandBuffer { name = "UGEVR BuiltIn Shadow Reuse" };
            if (eye1CleanupCmd == null)
                eye1CleanupCmd = new CommandBuffer { name = "UGEVR BuiltIn Shadow Reuse Cleanup" };

            try
            {
                priorBeforeMaskSentinel = Shader.GetGlobalVector(beforeMaskSentinelPropId);
                priorAfterMaskSentinel = Shader.GetGlobalVector(afterMaskSentinelPropId);
                eye1SentinelsWritten = true;
                Shader.SetGlobalVector(beforeMaskSentinelPropId, Vector4.zero);
                Shader.SetGlobalVector(afterMaskSentinelPropId, Vector4.zero);

                // Rebind Eye 0's persistent shadow map and cascade transforms immediately before
                // Unity's screen-space shadowmask collect pass resolves Eye 1's shadowmask.
                eye1RebindCmd.Clear();
                eye1RebindCmd.SetGlobalTexture(shadowMapTexturePropId, new RenderTargetIdentifier(capturedShadowMap));
                eye1RebindCmd.SetGlobalMatrixArray(worldToShadowPropId, capturedMatrices);
                eye1RebindCmd.SetGlobalVectorArray(shadowSplitSpheresPropId, capturedSpheres);
                eye1RebindCmd.SetGlobalVector(shadowSplitSqRadiiPropId, capturedSplitSqRadii);
                eye1RebindCmd.SetGlobalVector(beforeMaskSentinelPropId, MakeSentinel(pairId, lightId, 3));

                // Restore every shadow global written by eye1RebindCmd once CollectShadows finishes.
                eye1CleanupCmd.Clear();
                eye1CleanupCmd.SetGlobalTexture(capturedShadowMapPropId, new RenderTargetIdentifier(BuiltinRenderTextureType.None));
                eye1CleanupCmd.SetGlobalTexture(shadowMapTexturePropId,
                    priorEye1ShadowMapTexture != null
                        ? new RenderTargetIdentifier(priorEye1ShadowMapTexture)
                        : new RenderTargetIdentifier(BuiltinRenderTextureType.None));
                if (hasPriorEye1Matrices)
                    eye1CleanupCmd.SetGlobalMatrixArray(worldToShadowPropId, priorEye1Matrices);
                if (hasPriorEye1Spheres)
                    eye1CleanupCmd.SetGlobalVectorArray(shadowSplitSpheresPropId, priorEye1Spheres);
                eye1CleanupCmd.SetGlobalVector(shadowSplitSqRadiiPropId, priorEye1SplitSqRadii);
                eye1CleanupCmd.SetGlobalVector(afterMaskSentinelPropId, MakeSentinel(pairId, lightId, 4));

                eye1RebindAttached = true;
                light.AddCommandBuffer(LightEvent.BeforeScreenspaceMask, eye1RebindCmd);

                eye1CleanupAttached = true;
                light.AddCommandBuffer(LightEvent.AfterScreenspaceMask, eye1CleanupCmd);

                // Generation-only suppression: keep light.shadows unchanged so SHADOWS_SCREEN and
                // CollectShadows remain active on Eye 1 while culling redundant shadow casters.
                eye1LayerCullMutated = true;
                setLayerShadowCullDistances(light, SuppressedLayerCullDistances);

                savedCustomResolution = light.shadowCustomResolution;
                if (savedCustomResolution != MinSuppressedShadowResolution)
                {
                    eye1CustomResolutionMutated = true;
                    light.shadowCustomResolution = MinSuppressedShadowResolution;
                }

                return true;
            }
            catch
            {
                EndEye1Reuse(light);
                failReason = "eye1_reuse_arm_failed";
                return false;
            }
        }

        public bool VerifyEye1Reuse(Camera camera, Light light, long pairId, out string failReason)
        {
            failReason = null;
            if (!IsReady || camera == null || light == null || pairId != capturedPairId ||
                light.GetInstanceID() != capturedLightId)
            {
                failReason = "eye1_invalid_state";
                return false;
            }

            int lightId = light.GetInstanceID();
            Vector4 observedBefore = Shader.GetGlobalVector(beforeMaskSentinelPropId);
            Vector4 observedAfter = Shader.GetGlobalVector(afterMaskSentinelPropId);
            if (!SentinelMatches(observedBefore, MakeSentinel(pairId, lightId, 3)) ||
                !SentinelMatches(observedAfter, MakeSentinel(pairId, lightId, 4)))
            {
                failReason = "eye1_screenspace_mask_not_executed";
                return false;
            }
            return true;
        }

        public void EndEye1Reuse(Light light)
        {
            if (eye1CustomResolutionMutated)
            {
                eye1CustomResolutionMutated = false;
                if (light != null)
                {
                    try
                    {
                        if (light.shadowCustomResolution == MinSuppressedShadowResolution)
                            light.shadowCustomResolution = savedCustomResolution;
                    }
                    catch { }
                }
            }

            if (eye1LayerCullMutated)
            {
                eye1LayerCullMutated = false;
                if (light != null && getLayerShadowCullDistances != null && setLayerShadowCullDistances != null)
                {
                    try
                    {
                        // Conditional restore: only revert if the game did not write new distances during Eye 1.
                        var current = getLayerShadowCullDistances(light);
                        if (ArraysEqual32(current, SuppressedLayerCullDistances))
                            setLayerShadowCullDistances(light, savedLayerCullDistances);
                    }
                    catch { }
                }
            }

            if (eye1CleanupAttached)
            {
                eye1CleanupAttached = false;
                RemoveCommandBufferSafe(light, LightEvent.AfterScreenspaceMask, eye1CleanupCmd);
            }

            if (eye1RebindAttached)
            {
                eye1RebindAttached = false;
                RemoveCommandBufferSafe(light, LightEvent.BeforeScreenspaceMask, eye1RebindCmd);
            }

            if (eye1SentinelsWritten)
            {
                eye1SentinelsWritten = false;
                try { Shader.SetGlobalTexture(shadowMapTexturePropId, priorEye1ShadowMapTexture); } catch { }
                if (hasPriorEye1Matrices)
                {
                    try { Shader.SetGlobalMatrixArray(worldToShadowPropId, priorEye1Matrices); } catch { }
                }
                if (hasPriorEye1Spheres)
                {
                    try { Shader.SetGlobalVectorArray(shadowSplitSpheresPropId, priorEye1Spheres); } catch { }
                }
                try { Shader.SetGlobalVector(shadowSplitSqRadiiPropId, priorEye1SplitSqRadii); } catch { }
                try { Shader.SetGlobalVector(beforeMaskSentinelPropId, priorBeforeMaskSentinel); } catch { }
                try { Shader.SetGlobalVector(afterMaskSentinelPropId, priorAfterMaskSentinel); } catch { }
                priorEye1ShadowMapTexture = null;
                hasPriorEye1Matrices = false;
                hasPriorEye1Spheres = false;
                priorBeforeMaskSentinel = Vector4.zero;
                priorAfterMaskSentinel = Vector4.zero;
            }
        }

        static void RemoveCommandBufferSafe(Light light, LightEvent evt, CommandBuffer cmd)
        {
            if (cmd == null) return;
            if (light != null)
            {
                try { light.RemoveCommandBuffer(evt, cmd); }
                catch { cmd.Clear(); }
            }
            else
            {
                cmd.Clear();
            }
        }

        public void InvalidateCapture()
        {
            hasCaptured = false;
            capturedPairId = 0;
            capturedLightId = 0;
            capturedCascadeCount = 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            InvalidateCapture();
            EndEye1Reuse(null);
            EndEye0Capture(null);
            if (eye0CaptureCmd != null) { try { eye0CaptureCmd.Dispose(); } catch { } eye0CaptureCmd = null; }
            if (eye0BeforeMaskProbeCmd != null) { try { eye0BeforeMaskProbeCmd.Dispose(); } catch { } eye0BeforeMaskProbeCmd = null; }
            if (eye0AfterMaskProbeCmd != null) { try { eye0AfterMaskProbeCmd.Dispose(); } catch { } eye0AfterMaskProbeCmd = null; }
            if (eye1RebindCmd != null) { try { eye1RebindCmd.Dispose(); } catch { } eye1RebindCmd = null; }
            if (eye1CleanupCmd != null) { try { eye1CleanupCmd.Dispose(); } catch { } eye1CleanupCmd = null; }
            ReleaseCapturedShadowMap();
        }

        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        static bool IsValidNonZeroMatrix(Matrix4x4 m)
        {
            bool anyNonZero = false;
            for (int i = 0; i < 16; ++i)
            {
                float v = m[i];
                if (!IsFinite(v)) return false;
                if (v != 0f) anyNonZero = true;
            }
            return anyNonZero;
        }
    }

    // Opt-in, strictly fail-closed Built-in Pipeline directional shadow reuse coordinator.
    // Reuses Eye 0's directional shadow map on Eye 1 only when every pipeline, camera, light,
    // stereo union frustum, fingerprint, and Eye 0 execution proof succeeds. Guarantees atomic
    // restoration of all Camera, Light, CommandBuffer, and shader state in finally blocks,
    // with 0 B steady-state heap allocations per stereo pair.
    public sealed class BuiltInShadowReuse : IDisposable
    {
        public const double MaxOvercullVolumeRatio = 8.0;
        public const double MinForwardCosine = 0.5;
        public const double ContainmentEpsilon = 1e-4;

        readonly BuiltInShadowReuseConfig config;
        readonly IBuiltInShadowBackend backend;
        readonly bool ownsBackend;
        readonly Func<bool> isBuiltInPipeline;
        readonly Func<Light[]> findLights;
        readonly Func<Light> getSunLight;
        readonly Func<int> getFrameCount;
        readonly Action<string> logInfo;

        readonly float[] unionMatrix16 = new float[16];
        readonly float[] scratchView16 = new float[16];
        readonly float[] scratchProj16 = new float[16];
        readonly double[] cascadeSplits = new double[StereoShadowCascadePlanner.MaxCascades];
        readonly StereoShadowCascade[] plannedCascades = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];

        readonly Camera.CameraCallback onPreRenderCallback;
        bool sceneSubscribed;

        // Cached light discovery state (refreshed before every Eye 0 capture and Eye 1 reuse).
        Light cachedSun;
        Light cachedLight;
        int discoveredDirectionalCount;

        // Active pair state.
        bool pairActive;
        bool pairEligible;
        long pairGeneration;
        Camera pairCamera;
        Light pairLight;
        Light pairSun;
        int pairCascadeCount;
        float pairShadowDistance;
        BuiltInShadowFingerprint pairFingerprint;

        // Active eye state.
        bool eyeScopeActive;
        long eyeScopeGeneration;
        int activeEyeIndex = -1;
        BuiltInShadowReuseAction activeAction = BuiltInShadowReuseAction.Disabled;
        bool eye0Completed;
        bool eye0Verified;
        bool eye1Attempted;
        bool eye1Completed;
        bool widenedCullingMatrix;
        bool preRenderSubscribed;
        int preRenderObservedCount;
        bool disposed;

        public bool IsEnabled => !disposed && config.Enabled;
        public bool InvalidEnvironmentValue => config.InvalidEnvironmentValue;
        public bool IsPairActive => pairActive;
        public bool IsEyeScopeActive => eyeScopeActive;
        public BuiltInShadowReuseAction ActiveAction => activeAction;
        public Light CachedDirectionalLight => cachedLight;
        public long TotalPairs { get; private set; }
        public long Eye0CapturesAttempted { get; private set; }
        public long Eye0CapturesVerified { get; private set; }
        public long Eye1ReusesCompleted { get; private set; }
        public long FallbackCount { get; private set; }
        public string LastFallbackReason { get; private set; }

        public struct PairLease : IDisposable
        {
            BuiltInShadowReuse owner;
            readonly long generation;

            public bool Active => owner != null;

            internal PairLease(BuiltInShadowReuse owner, long generation)
            {
                this.owner = owner;
                this.generation = generation;
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndPair(generation);
                }
            }
        }

        public struct EyeLease : IDisposable
        {
            BuiltInShadowReuse owner;
            readonly long generation;
            public readonly BuiltInShadowReuseAction Action;

            public bool Active => owner != null &&
                (Action == BuiltInShadowReuseAction.CaptureEye0 || Action == BuiltInShadowReuseAction.ReuseEye1);

            internal EyeLease(BuiltInShadowReuse owner, long generation, BuiltInShadowReuseAction action)
            {
                this.owner = owner;
                this.generation = generation;
                Action = action;
            }

            public bool CompleteEye()
            {
                return owner == null || owner.CompleteActiveEye(generation);
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndEye(generation);
                }
            }
        }

        public BuiltInShadowReuse(
            BuiltInShadowReuseConfig config,
            IBuiltInShadowBackend backend = null,
            Func<bool> isBuiltInPipeline = null,
            Func<Light[]> findLights = null,
            Func<Light> getSunLight = null,
            Func<int> getFrameCount = null,
            Action<string> logInfo = null)
        {
            this.config = config;
            this.isBuiltInPipeline = isBuiltInPipeline ?? DefaultIsBuiltInPipeline;
            this.findLights = findLights ?? FindUnityLights;
            this.getSunLight = getSunLight ?? DefaultGetSunLight;
            this.getFrameCount = getFrameCount ?? DefaultGetFrameCount;
            this.logInfo = logInfo;

            onPreRenderCallback = OnCameraPreRender;

            if (config.Enabled)
            {
                if (backend != null)
                {
                    this.backend = backend;
                    ownsBackend = false;
                }
                else
                {
                    this.backend = new UnityBuiltInShadowBackend();
                    ownsBackend = true;
                }

                SceneManager.activeSceneChanged += OnActiveSceneChanged;
                try
                {
                    SceneManager.sceneLoaded += OnSceneLoaded;
                    try { SceneManager.sceneUnloaded += OnSceneUnloaded; }
                    catch
                    {
                        SceneManager.sceneLoaded -= OnSceneLoaded;
                        throw;
                    }
                }
                catch { SceneManager.activeSceneChanged -= OnActiveSceneChanged; throw; }
                sceneSubscribed = true;

                Camera.onPreRender += onPreRenderCallback;
                preRenderSubscribed = true;
            }
        }

        static bool DefaultIsBuiltInPipeline() => ViewmodelPass.BuiltIn;
        static Light DefaultGetSunLight() => RenderSettings.sun;
        static int DefaultGetFrameCount() => Time.frameCount;

        static Light[] FindUnityLights()
        {
            var objects = UnityEngine.Object.FindObjectsOfType(typeof(Light));
            if (objects == null || objects.Length == 0)
                return new Light[0];
            var result = new Light[objects.Length];
            for (int i = 0; i < objects.Length; ++i)
                result[i] = objects[i] as Light;
            return result;
        }

        void OnActiveSceneChanged(Scene previous, Scene next)
        {
            InvalidateLightDiscovery();
            InvalidateActiveCapture();
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            InvalidateLightDiscovery();
            InvalidateActiveCapture();
        }

        void OnSceneUnloaded(Scene scene)
        {
            InvalidateLightDiscovery();
            InvalidateActiveCapture();
        }

        public void InvalidateLightDiscovery()
        {
            cachedSun = null;
            cachedLight = null;
            discoveredDirectionalCount = 0;
        }

        public void InvalidateActiveCapture()
        {
            eye0Verified = false;
            if (backend != null)
                backend.InvalidateCapture();
        }

        public PairLease BeginPair(
            Camera camera,
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            bool allowUnionCulling = true)
        {
            if (!IsEnabled)
                return default(PairLease);

            if (pairActive || eyeScopeActive)
                throw new InvalidOperationException("Nested BuiltInShadowReuse.BeginPair is not supported.");

            long gen = ++pairGeneration;
            pairActive = true;
            pairEligible = false;
            pairCamera = camera;
            pairLight = null;
            pairCascadeCount = 0;
            pairShadowDistance = 0f;
            pairFingerprint = default(BuiltInShadowFingerprint);
            eye0Completed = false;
            eye0Verified = false;
            eye1Attempted = false;
            eye1Completed = false;
            TotalPairs++;

            if (backend == null || !backend.IsReady)
            {
                RecordFallback("backend_unavailable");
                return new PairLease(this, gen);
            }

            if (!SafeIsBuiltInPipeline())
            {
                RecordFallback("srp_pipeline");
                return new PairLease(this, gen);
            }

            if (camera == null)
            {
                RecordFallback("camera_missing");
                return new PairLease(this, gen);
            }

            if (camera.orthographic)
            {
                RecordFallback("orthographic_camera");
                return new PairLease(this, gen);
            }

            if (camera.cullingMask == 0)
            {
                RecordFallback("empty_culling_mask");
                return new PairLease(this, gen);
            }

            if (!allowUnionCulling)
            {
                RecordFallback("union_culling_disallowed");
                return new PairLease(this, gen);
            }

            if (QualitySettings.shadows == ShadowQuality.Disable)
            {
                RecordFallback("quality_shadows_disabled");
                return new PairLease(this, gen);
            }

            float shadowDistance = QualitySettings.shadowDistance;
            if (float.IsNaN(shadowDistance) || float.IsInfinity(shadowDistance) || shadowDistance <= 0f)
            {
                RecordFallback("shadow_distance_zero");
                return new PairLease(this, gen);
            }

            int cascadeCount = QualitySettings.shadowCascades;
            if (!TryPopulateCascadeSplits(cascadeCount, cascadeSplits))
            {
                RecordFallback("invalid_cascade_configuration");
                return new PairLease(this, gen);
            }

            string lightReason;
            Light primaryLight = ResolvePrimaryDirectionalLight(out lightReason);
            if (primaryLight == null)
            {
                RecordFallback(lightReason);
                return new PairLease(this, gen);
            }

            if ((camera.cullingMask & primaryLight.cullingMask) == 0)
            {
                RecordFallback("light_mask_disjoint");
                return new PairLease(this, gen);
            }

            if (!(primaryLight.shadowStrength > 0f))
            {
                RecordFallback("shadow_strength_zero");
                return new PairLease(this, gen);
            }

            string frustumReason;
            if (!TryBuildAndVerifyUnionFrustum(
                    leftPose, leftFrustum, rightPose, rightFrustum,
                    shadowDistance, cascadeCount, out frustumReason))
            {
                RecordFallback(frustumReason);
                return new PairLease(this, gen);
            }

            int frame = getFrameCount();
            var fp = BuiltInShadowFingerprint.Compute(camera, primaryLight, frame, cascadeCount, shadowDistance, cascadeSplits);
            if (!fp.IsValid)
            {
                RecordFallback("invalid_light_fingerprint");
                return new PairLease(this, gen);
            }

            pairEligible = true;
            pairLight = primaryLight;
            pairSun = getSunLight();
            pairCascadeCount = cascadeCount;
            pairShadowDistance = shadowDistance;
            pairFingerprint = fp;
            return new PairLease(this, gen);
        }

        public EyeLease BeginEye(int eyeIndex, Camera camera)
        {
            if (eyeIndex != 0 && eyeIndex != 1)
                throw new ArgumentOutOfRangeException("eyeIndex");
            if (eyeScopeActive)
                throw new InvalidOperationException("Nested BuiltInShadowReuse.BeginEye is not supported.");
            if (!IsEnabled)
                return new EyeLease(null, 0, BuiltInShadowReuseAction.Disabled);

            if (!pairActive || !pairEligible)
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);

            if (eyeIndex == 0)
                return BeginEye0(camera);

            return BeginEye1(camera);
        }

        EyeLease BeginEye0(Camera camera)
        {
            if (eye0Completed || eye0Verified)
            {
                RecordFallback("duplicate_eye0");
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
            }

            if (!ValidateEyeInvariants(camera, out string reason, out BuiltInShadowFingerprint currentFp))
            {
                InvalidateActiveCapture();
                RecordFallback(reason);
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
            }

            // Widen Eye 0's culling frustum to the conservative stereo union ONLY when
            // camera.cullingMatrix is automatic. Never overwrite a game-supplied override.
            Matrix4x4 savedCulling = camera.cullingMatrix;
            camera.ResetCullingMatrix();
            bool wasAutomatic = UnityValue.ExactFiniteMatrixEqual(savedCulling, camera.cullingMatrix);
            if (!wasAutomatic)
            {
                camera.cullingMatrix = savedCulling;
                RecordFallback("custom_culling_matrix");
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
            }

            long gen = ++eyeScopeGeneration;
            eyeScopeActive = true;
            activeEyeIndex = 0;
            activeAction = BuiltInShadowReuseAction.CaptureEye0;
            eye0Completed = false;
            eye0Verified = false;
            preRenderObservedCount = 0;

            try
            {
                widenedCullingMatrix = true;
                ApplyUnionCullingMatrix(camera, unionMatrix16);

                string backendReason;
                if (!backend.BeginEye0Capture(camera, pairLight, pairGeneration, pairCascadeCount, plannedCascades, out backendReason))
                {
                    UnwindEye0();
                    RecordFallback(backendReason ?? "eye0_capture_arm_failed");
                    return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
                }

                Eye0CapturesAttempted++;
                pairFingerprint = currentFp;
                return new EyeLease(this, gen, BuiltInShadowReuseAction.CaptureEye0);
            }
            catch
            {
                UnwindEye0();
                RecordFallback("eye0_arm_exception");
                throw;
            }
        }

        EyeLease BeginEye1(Camera camera)
        {
            if (eye1Attempted)
            {
                RecordFallback("duplicate_eye1");
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
            }
            eye1Attempted = true;

            if (!eye0Verified)
            {
                RecordFallback("eye0_capture_not_verified");
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
            }

            if (!ValidateEyeInvariants(camera, out string reason, out BuiltInShadowFingerprint _))
            {
                InvalidateActiveCapture();
                RecordFallback(reason);
                return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
            }

            long gen = ++eyeScopeGeneration;
            eyeScopeActive = true;
            activeEyeIndex = 1;
            activeAction = BuiltInShadowReuseAction.ReuseEye1;
            eye1Completed = false;

            try
            {
                string backendReason;
                if (!backend.BeginEye1Reuse(camera, pairLight, pairGeneration, out backendReason))
                {
                    UnwindEye1();
                    InvalidateActiveCapture();
                    RecordFallback(backendReason ?? "eye1_reuse_arm_failed");
                    return new EyeLease(null, 0, BuiltInShadowReuseAction.FallbackPerEye);
                }

                return new EyeLease(this, gen, BuiltInShadowReuseAction.ReuseEye1);
            }
            catch
            {
                UnwindEye1();
                InvalidateActiveCapture();
                RecordFallback("eye1_arm_exception");
                throw;
            }
        }

        bool CompleteActiveEye(long generation)
        {
            if (!eyeScopeActive || generation != eyeScopeGeneration)
                return false;

            if (activeEyeIndex == 0)
            {
                eye0Completed = true;
                if (preRenderObservedCount != 1)
                {
                    eye0Verified = false;
                    InvalidateActiveCapture();
                    RecordFallback("eye0_render_unobserved");
                    return false;
                }

                if (!ValidateEyeInvariants(pairCamera, out string reason, out BuiltInShadowFingerprint _))
                {
                    eye0Verified = false;
                    InvalidateActiveCapture();
                    RecordFallback("eye0_post_" + reason);
                    return false;
                }

                string verifyReason;
                if (backend.VerifyAndCommitEye0Capture(pairCamera, pairLight, pairGeneration, pairCascadeCount, plannedCascades, out verifyReason))
                {
                    eye0Verified = true;
                    Eye0CapturesVerified++;
                    return true;
                }
                else
                {
                    eye0Verified = false;
                    InvalidateActiveCapture();
                    RecordFallback(verifyReason ?? "eye0_capture_unverified");
                    return false;
                }
            }
            else if (activeEyeIndex == 1)
            {
                eye1Completed = true;
                string verifyReason;
                if (backend.VerifyEye1Reuse(pairCamera, pairLight, pairGeneration, out verifyReason))
                {
                    Eye1ReusesCompleted++;
                    return true;
                }
                InvalidateActiveCapture();
                RecordFallback(verifyReason ?? "eye1_reuse_unverified");
                return false;
            }
            return false;
        }

        void EndEye(long generation)
        {
            if (!eyeScopeActive || generation != eyeScopeGeneration)
                return;

            if (activeEyeIndex == 0)
            {
                bool completed = eye0Completed;
                UnwindEye0();
                if (!completed)
                {
                    eye0Verified = false;
                    InvalidateActiveCapture();
                    RecordFallback("eye0_aborted");
                }
            }
            else if (activeEyeIndex == 1)
            {
                bool completed = eye1Completed;
                UnwindEye1();
                InvalidateActiveCapture();
                if (!completed)
                    RecordFallback("eye1_aborted");
            }
        }

        void UnwindEye0()
        {
            try
            {
                if (backend != null)
                    backend.EndEye0Capture(pairLight);
            }
            finally
            {
                if (widenedCullingMatrix)
                {
                    widenedCullingMatrix = false;
                    if (pairCamera != null)
                    {
                        try { pairCamera.ResetCullingMatrix(); } catch { }
                    }
                }

                eyeScopeActive = false;
                activeEyeIndex = -1;
                activeAction = BuiltInShadowReuseAction.Disabled;
            }
        }

        void UnwindEye1()
        {
            try
            {
                if (backend != null)
                    backend.EndEye1Reuse(pairLight);
            }
            finally
            {
                eyeScopeActive = false;
                activeEyeIndex = -1;
                activeAction = BuiltInShadowReuseAction.Disabled;
            }
        }

        void EndPair(long generation)
        {
            if (!pairActive || generation != pairGeneration)
                return;

            if (eyeScopeActive)
                EndEye(eyeScopeGeneration);

            InvalidateActiveCapture();
            pairActive = false;
            pairEligible = false;
            pairCamera = null;
            pairLight = null;
            pairSun = null;
            pairCascadeCount = 0;
            pairShadowDistance = 0f;
            pairFingerprint = default(BuiltInShadowFingerprint);
            eye0Completed = false;
            eye0Verified = false;
            eye1Attempted = false;
            eye1Completed = false;
        }

        bool ValidateEyeInvariants(Camera camera, out string reason, out BuiltInShadowFingerprint currentFp)
        {
            reason = null;
            currentFp = default(BuiltInShadowFingerprint);

            if (!SafeIsBuiltInPipeline())
            {
                reason = "srp_pipeline";
                return false;
            }

            if (camera == null || !ReferenceEquals(camera, pairCamera))
            {
                reason = "camera_changed";
                return false;
            }

            if (camera.orthographic)
            {
                reason = "orthographic_camera";
                return false;
            }

            if (!IsValidShadowCastingDirectional(pairLight))
            {
                InvalidateLightDiscovery();
                reason = "light_invalidated";
                return false;
            }

            Light sun = getSunLight();
            if (!ReferenceEquals(sun, pairSun))
            {
                InvalidateLightDiscovery();
                reason = "sun_changed";
                return false;
            }

            // Always revalidate directional-light uniqueness before Eye 0 capture and Eye 1 reuse
            // so newly enabled/spawned lights or additive scenes cannot combine mismatched shadow state.
            string uniqueReason;
            Light uniqueLight = ResolvePrimaryDirectionalLight(out uniqueReason);
            if (uniqueLight == null)
            {
                reason = uniqueReason ?? "light_invalidated";
                return false;
            }
            if (!ReferenceEquals(uniqueLight, pairLight))
            {
                reason = "light_changed";
                return false;
            }

            if (QualitySettings.shadows == ShadowQuality.Disable)
            {
                reason = "quality_shadows_disabled";
                return false;
            }

            int cascades = QualitySettings.shadowCascades;
            float distance = QualitySettings.shadowDistance;
            if (cascades != pairCascadeCount || distance != pairShadowDistance ||
                !TryPopulateCascadeSplits(cascades, cascadeSplits))
            {
                reason = "shadow_settings_mutated";
                return false;
            }

            int frame = getFrameCount();
            if (frame != pairFingerprint.FrameCount)
            {
                reason = "frame_mismatch";
                return false;
            }

            if (camera.cullingMask != pairFingerprint.CameraCullingMask)
            {
                reason = "culling_mask_mutated";
                return false;
            }

            currentFp = BuiltInShadowFingerprint.Compute(camera, pairLight, frame, cascades, distance, cascadeSplits);
            if (!currentFp.IsValid || !currentFp.Equals(pairFingerprint))
            {
                reason = "fingerprint_mutated";
                return false;
            }

            return true;
        }

        Light ResolvePrimaryDirectionalLight(out string failReason)
        {
            failReason = null;
            Light currentSun = getSunLight();
            RefreshDirectionalLights(currentSun);

            if (discoveredDirectionalCount == 0)
            {
                failReason = "no_directional_shadow_light";
                return null;
            }

            if (discoveredDirectionalCount > 1)
            {
                failReason = "multiple_directional_shadow_lights";
                return null;
            }

            if (!IsValidShadowCastingDirectional(cachedLight))
            {
                failReason = "no_directional_shadow_light";
                return null;
            }

            return cachedLight;
        }

        void RefreshDirectionalLights(Light currentSun)
        {
            cachedSun = currentSun;
            cachedLight = null;
            discoveredDirectionalCount = 0;

            Light[] allLights = findLights != null ? findLights() : null;
            if (allLights == null || allLights.Length == 0)
            {
                if (IsValidShadowCastingDirectional(currentSun))
                {
                    cachedLight = currentSun;
                    discoveredDirectionalCount = 1;
                }
                return;
            }

            Light found = null;
            int count = 0;
            bool sunSeen = false;
            for (int i = 0; i < allLights.Length; ++i)
            {
                Light candidate = allLights[i];
                if (!IsValidShadowCastingDirectional(candidate))
                    continue;
                if (ReferenceEquals(candidate, currentSun))
                    sunSeen = true;
                found = candidate;
                count++;
            }

            if (!sunSeen && IsValidShadowCastingDirectional(currentSun))
            {
                found = currentSun;
                count++;
            }

            discoveredDirectionalCount = count;
            cachedLight = count == 1 ? found : null;
        }

        public static bool IsValidShadowCastingDirectional(Light light)
        {
            if (light == null) return false;
            if (!light.enabled) return false;
            GameObject go = light.gameObject;
            if (go == null || !go.activeInHierarchy) return false;
            return light.type == LightType.Directional && light.shadows != LightShadows.None;
        }

        bool TryPopulateCascadeSplits(int cascadeCount, double[] dstSplits)
        {
            if (cascadeCount == 1)
            {
                dstSplits[0] = 1.0;
                return true;
            }

            if (cascadeCount == 2)
            {
                float s2 = QualitySettings.shadowCascade2Split;
                if (float.IsNaN(s2) || float.IsInfinity(s2) || s2 <= 0f || s2 >= 1f)
                    return false;
                dstSplits[0] = s2;
                dstSplits[1] = 1.0;
                return true;
            }

            if (cascadeCount == 4)
            {
                Vector3 s4 = QualitySettings.shadowCascade4Split;
                if (float.IsNaN(s4.x) || float.IsNaN(s4.y) || float.IsNaN(s4.z) ||
                    float.IsInfinity(s4.x) || float.IsInfinity(s4.y) || float.IsInfinity(s4.z) ||
                    !(s4.x > 0f && s4.y > s4.x && s4.z > s4.y && s4.z < 1f))
                    return false;
                dstSplits[0] = s4.x;
                dstSplits[1] = s4.y;
                dstSplits[2] = s4.z;
                dstSplits[3] = 1.0;
                return true;
            }

            return false;
        }

        bool TryBuildAndVerifyUnionFrustum(
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            float shadowDistance,
            int cascadeCount,
            out string failReason)
        {
            failReason = null;
            if (!IsValidFrustum(leftFrustum) || !IsValidFrustum(rightFrustum))
            {
                failReason = "invalid_eye_frustum";
                return false;
            }

            Position fwdL = leftPose.Rotation.Rotate(new Position(0, 0, 1));
            Position fwdR = rightPose.Rotation.Rotate(new Position(0, 0, 1));
            double fwdDot = fwdL.X * fwdR.X + fwdL.Y * fwdR.Y + fwdL.Z * fwdR.Z;
            if (double.IsNaN(fwdDot) || fwdDot < MinForwardCosine)
            {
                failReason = "divergent_eye_orientations";
                return false;
            }

            double leftShadowFar = Math.Min(leftFrustum.Far, shadowDistance);
            double rightShadowFar = Math.Min(rightFrustum.Far, shadowDistance);
            if (leftShadowFar <= leftFrustum.Near || rightShadowFar <= rightFrustum.Near)
            {
                failReason = "shadow_distance_below_near";
                return false;
            }

            var clampedLeft = new EyeFrustum(
                leftFrustum.Left, leftFrustum.Right, leftFrustum.Bottom, leftFrustum.Top,
                leftFrustum.Near, leftShadowFar);
            var clampedRight = new EyeFrustum(
                rightFrustum.Left, rightFrustum.Right, rightFrustum.Bottom, rightFrustum.Top,
                rightFrustum.Near, rightShadowFar);

            // Build the full-far conservative stereo union for camera.cullingMatrix so distant
            // non-shadowed geometry is never clipped in Eye 0 while still enclosing Eye 1's
            // shadow-distance frustum completely.
            StereoUnionFrustum sceneUnion;
            StereoUnionFrustum shadowUnion;
            try
            {
                sceneUnion = StereoUnionFrustumBuilder.Build(leftPose, leftFrustum, rightPose, rightFrustum);
                shadowUnion = StereoUnionFrustumBuilder.Build(leftPose, clampedLeft, rightPose, clampedRight);
            }
            catch
            {
                failReason = "union_frustum_build_failed";
                return false;
            }

            if (double.IsNaN(sceneUnion.UnionVolume) || double.IsInfinity(sceneUnion.UnionVolume) ||
                sceneUnion.UnionVolume <= 0.0 ||
                double.IsNaN(sceneUnion.OvercullVolumeRatio) || sceneUnion.OvercullVolumeRatio > MaxOvercullVolumeRatio ||
                double.IsNaN(shadowUnion.UnionVolume) || double.IsInfinity(shadowUnion.UnionVolume) ||
                shadowUnion.UnionVolume <= 0.0 ||
                double.IsNaN(shadowUnion.OvercullVolumeRatio) || shadowUnion.OvercullVolumeRatio > MaxOvercullVolumeRatio)
            {
                failReason = "union_frustum_degenerate";
                return false;
            }

            if (!UnionContainsAllEyeCorners(ref sceneUnion, leftPose, leftFrustum) ||
                !UnionContainsAllEyeCorners(ref sceneUnion, rightPose, rightFrustum) ||
                !UnionContainsAllEyeCorners(ref shadowUnion, leftPose, clampedLeft) ||
                !UnionContainsAllEyeCorners(ref shadowUnion, rightPose, clampedRight))
            {
                failReason = "union_frustum_coverage_failed";
                return false;
            }

            int planned;
            try
            {
                planned = StereoShadowCascadePlanner.PlanCascades(
                    leftPose, clampedLeft, rightPose, clampedRight,
                    shadowDistance, cascadeCount, cascadeSplits, plannedCascades);
            }
            catch
            {
                failReason = "cascade_plan_failed";
                return false;
            }

            if (planned != cascadeCount)
            {
                failReason = "cascade_plan_incomplete";
                return false;
            }

            sceneUnion.WriteCullingMatrix(unionMatrix16, scratchView16, scratchProj16);
            for (int i = 0; i < 16; ++i)
            {
                if (float.IsNaN(unionMatrix16[i]) || float.IsInfinity(unionMatrix16[i]))
                {
                    failReason = "union_culling_matrix_nonfinite";
                    return false;
                }
            }

            return true;
        }

        static bool IsValidFrustum(EyeFrustum f)
        {
            return IsFinite(f.Left) && IsFinite(f.Right) && IsFinite(f.Bottom) &&
                   IsFinite(f.Top) && IsFinite(f.Near) && IsFinite(f.Far) &&
                   f.Near > 0.0 && f.Far > f.Near && f.Left < f.Right && f.Bottom < f.Top;
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        static bool UnionContainsAllEyeCorners(ref StereoUnionFrustum union, RigidPose pose, EyeFrustum f)
        {
            double k = f.Far / f.Near;
            double lN = f.Left, rN = f.Right, bN = f.Bottom, tN = f.Top;
            double lF = lN * k, rF = rN * k, bF = bN * k, tF = tN * k;

            return ContainsCorner(ref union, pose, lN, bN, f.Near) &&
                   ContainsCorner(ref union, pose, rN, bN, f.Near) &&
                   ContainsCorner(ref union, pose, rN, tN, f.Near) &&
                   ContainsCorner(ref union, pose, lN, tN, f.Near) &&
                   ContainsCorner(ref union, pose, lF, bF, f.Far) &&
                   ContainsCorner(ref union, pose, rF, bF, f.Far) &&
                   ContainsCorner(ref union, pose, rF, tF, f.Far) &&
                   ContainsCorner(ref union, pose, lF, tF, f.Far);
        }

        static bool ContainsCorner(ref StereoUnionFrustum union, RigidPose pose, double x, double y, double z)
        {
            Position world = pose.Position + pose.Rotation.Rotate(new Position(x, y, z));
            return union.ContainsPoint(world, ContainmentEpsilon);
        }

        static void ApplyUnionCullingMatrix(Camera camera, float[] m)
        {
            var mat = new Matrix4x4();
            for (int col = 0; col < 4; ++col)
                for (int row = 0; row < 4; ++row)
                    mat[row, col] = m[row + 4 * col];
            camera.cullingMatrix = mat;
        }

        void OnCameraPreRender(Camera rendering)
        {
            if (eyeScopeActive && activeEyeIndex == 0 && rendering != null && ReferenceEquals(rendering, pairCamera))
                preRenderObservedCount++;
        }

        bool SafeIsBuiltInPipeline()
        {
            try { return isBuiltInPipeline != null && isBuiltInPipeline(); }
            catch { return false; }
        }

        void RecordFallback(string reason)
        {
            FallbackCount++;
            LastFallbackReason = reason;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            if (preRenderSubscribed)
            {
                preRenderSubscribed = false;
                try { Camera.onPreRender -= onPreRenderCallback; } catch { }
            }

            if (sceneSubscribed)
            {
                sceneSubscribed = false;
                try { SceneManager.activeSceneChanged -= OnActiveSceneChanged; } catch { }
                try { SceneManager.sceneLoaded -= OnSceneLoaded; } catch { }
                try { SceneManager.sceneUnloaded -= OnSceneUnloaded; } catch { }
            }

            if (pairActive)
                EndPair(pairGeneration);
            else if (eyeScopeActive)
                EndEye(eyeScopeGeneration);

            InvalidateLightDiscovery();

            if (ownsBackend && backend != null)
            {
                try { backend.Dispose(); } catch { }
            }

            if (logInfo != null && TotalPairs > 0)
            {
                try
                {
                    logInfo("BUILTIN_SHADOW_REUSE pairs=" + TotalPairs +
                        " eye0Attempted=" + Eye0CapturesAttempted +
                        " eye0Verified=" + Eye0CapturesVerified +
                        " eye1Reused=" + Eye1ReusesCompleted +
                        " fallbacks=" + FallbackCount +
                        " lastFallback=" + (LastFallbackReason ?? "none"));
                }
                catch { }
            }
        }
    }
}
