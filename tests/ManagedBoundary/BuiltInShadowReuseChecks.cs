using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    public enum LightType { Spot = 0, Directional = 1, Point = 2, Area = 3 }
    public enum LightShadows { None = 0, Hard = 1, Soft = 2 }
    public enum ShadowResolution { Low = 0, Medium = 1, High = 2, VeryHigh = 3 }
    public enum ShadowProjection { CloseFit = 0, StableFit = 1 }

    public static class RenderSettings
    {
        public static Light sun;
    }

    public static partial class QualitySettings
    {
        public static float shadowCascade2Split = 0.33333334f;
        public static Vector3 shadowCascade4Split = new Vector3(0.06666667f, 0.2f, 0.46666667f);
        public static ShadowResolution shadowResolution = ShadowResolution.High;
        public static ShadowProjection shadowProjection = ShadowProjection.StableFit;
    }

    public static partial class SystemInfo
    {
        public static bool supportsShadows = true;
        public static CopyTextureSupport copyTextureSupport = CopyTextureSupport.Basic;
    }

    public partial class Camera
    {
        public RenderingPath actualRenderingPath => renderingPath;
    }

    public partial class RenderTexture
    {
        public RenderTexture() { }

        public RenderTexture(int width, int height, int depth, RenderTextureFormat format)
        {
            this.width = width;
            this.height = height;
            this.depth = depth;
            this.format = format;
            created = false;
        }

        public bool Create()
        {
            created = width > 0 && height > 0;
            return created;
        }

        public void Release()
        {
            created = false;
        }
    }

    public partial class Shader
    {
        static readonly Dictionary<string, int> PropertyIds = new Dictionary<string, int>(StringComparer.Ordinal);
        static int nextPropertyId = 1;
        static readonly Dictionary<int, Texture> GlobalTextures = new Dictionary<int, Texture>();
        static readonly Dictionary<int, Matrix4x4[]> GlobalMatrixArrays = new Dictionary<int, Matrix4x4[]>();
        static readonly Dictionary<int, Vector4[]> GlobalVectorArrays = new Dictionary<int, Vector4[]>();
        static readonly Dictionary<int, Vector4> GlobalVectors = new Dictionary<int, Vector4>();

        public static void ResetGlobalsForTest()
        {
            GlobalTextures.Clear();
            GlobalMatrixArrays.Clear();
            GlobalVectorArrays.Clear();
            GlobalVectors.Clear();
        }

        public static int PropertyToID(string name)
        {
            int id;
            if (!PropertyIds.TryGetValue(name, out id))
            {
                id = nextPropertyId++;
                PropertyIds[name] = id;
            }
            return id;
        }

        public static Texture GetGlobalTexture(int nameID)
        {
            Texture value;
            return GlobalTextures.TryGetValue(nameID, out value) ? value : null;
        }

        public static void SetGlobalTexture(int nameID, Texture value)
        {
            GlobalTextures[nameID] = value;
        }

        public static void GetGlobalMatrixArray(int nameID, List<Matrix4x4> values)
        {
            values.Clear();
            Matrix4x4[] arr;
            if (GlobalMatrixArrays.TryGetValue(nameID, out arr) && arr != null)
            {
                for (int i = 0; i < arr.Length; ++i)
                    values.Add(arr[i]);
            }
        }

        public static void SetGlobalMatrixArray(int nameID, Matrix4x4[] values)
        {
            GlobalMatrixArrays[nameID] = values;
        }

        public static void GetGlobalVectorArray(int nameID, List<Vector4> values)
        {
            values.Clear();
            Vector4[] arr;
            if (GlobalVectorArrays.TryGetValue(nameID, out arr) && arr != null)
            {
                for (int i = 0; i < arr.Length; ++i)
                    values.Add(arr[i]);
            }
        }

        public static void SetGlobalVectorArray(int nameID, Vector4[] values)
        {
            GlobalVectorArrays[nameID] = values;
        }

        public static Vector4 GetGlobalVector(int nameID)
        {
            Vector4 value;
            return GlobalVectors.TryGetValue(nameID, out value) ? value : Vector4.zero;
        }

        public static void SetGlobalVector(int nameID, Vector4 value)
        {
            GlobalVectors[nameID] = value;
        }
    }

    public class Light : Behaviour
    {
        public Transform transform = new Transform { rotation = new Quaternion(0, 0, 0, 1) };
        public LightType type = LightType.Directional;
        public LightShadows shadows = LightShadows.Soft;
        public float intensity = 1f;
        public float shadowStrength = 1f;
        public float shadowBias = 0.05f;
        public float shadowNormalBias = 0.4f;
        public float shadowNearPlane = 0.2f;
        public int cullingMask = -1;
        public LightShadowResolution shadowResolution = LightShadowResolution.FromQualitySettings;
        public int shadowCustomResolution = 2048;

        float[] layerCullDistances = new float[32];
        public int LayerCullReads;
        public int LayerCullWrites;
        public bool ThrowOnAddCommandBuffer;
        public bool ThrowOnRemoveCommandBuffer;

        public float[] layerShadowCullDistances
        {
            get { ++LayerCullReads; return layerCullDistances; }
            set { ++LayerCullWrites; layerCullDistances = value; }
        }

        readonly CommandBuffer[] buffers = new CommandBuffer[6];
        public int commandBufferCount => TotalAttachedBuffers;
        public int TotalAttachedBuffers
        {
            get
            {
                int count = 0;
                for (int i = 0; i < buffers.Length; ++i)
                    if (buffers[i] != null) ++count;
                return count;
            }
        }

        public CommandBuffer GetAttached(LightEvent evt) => buffers[(int)evt];

        public void AddCommandBuffer(LightEvent evt, CommandBuffer buffer)
        {
            if (ThrowOnAddCommandBuffer) throw new InvalidOperationException("Simulated AddCommandBuffer fault");
            buffers[(int)evt] = buffer;
        }

        public void RemoveCommandBuffer(LightEvent evt, CommandBuffer buffer)
        {
            if (ThrowOnRemoveCommandBuffer) throw new InvalidOperationException("Simulated RemoveCommandBuffer fault");
            if (ReferenceEquals(buffers[(int)evt], buffer))
                buffers[(int)evt] = null;
        }

        // Simulates Unity executing all CommandBuffers registered at `evt`.
        public void ExecuteCommandBufferEvent(LightEvent evt)
        {
            var cmd = buffers[(int)evt];
            if (cmd != null)
                cmd.ExecuteRecordedShadowOps();
        }
    }
}

namespace UnityEngine.Rendering
{
    public enum LightEvent
    {
        BeforeShadowMap = 0,
        AfterShadowMap = 1,
        BeforeScreenspaceMask = 2,
        AfterScreenspaceMask = 3,
        BeforeShadowMapPass = 4,
        AfterShadowMapPass = 5
    }

    public enum LightShadowResolution
    {
        FromQualitySettings = -1,
        Low = 0,
        Medium = 1,
        High = 2,
        VeryHigh = 3
    }

    public enum BuiltinRenderTextureType
    {
        None = 0,
        CurrentActive = 1
    }

    [Flags]
    public enum CopyTextureSupport
    {
        None = 0,
        Basic = 1
    }

    public struct RenderTargetIdentifier
    {
        public readonly BuiltinRenderTextureType BuiltinType;
        public readonly Texture Texture;

        public RenderTargetIdentifier(BuiltinRenderTextureType type)
        {
            BuiltinType = type;
            Texture = null;
        }

        public RenderTargetIdentifier(Texture tex)
        {
            BuiltinType = BuiltinRenderTextureType.None;
            Texture = tex;
        }
    }

    public partial class CommandBuffer
    {
        internal bool HasShadowCopy;
        internal RenderTargetIdentifier LastCopySrc;
        internal RenderTargetIdentifier LastCopyDst;
        internal int LastGlobalTextureId;
        internal RenderTargetIdentifier LastGlobalTextureValue;
        internal bool HasGlobalTexture;
        internal int LastGlobalMatrixArrayId;
        internal Matrix4x4[] LastGlobalMatrixArray;
        internal int LastGlobalVectorArrayId;
        internal Vector4[] LastGlobalVectorArray;
        internal int LastGlobalVectorId;
        internal Vector4 LastGlobalVector;
        internal bool HasGlobalVector;
        internal int ClearedCount;

        partial void ClearShadowOps()
        {
            ++ClearedCount;
            HasShadowCopy = false;
            HasGlobalTexture = false;
            LastGlobalTextureId = 0;
            LastGlobalTextureValue = default(RenderTargetIdentifier);
            LastGlobalMatrixArrayId = 0;
            LastGlobalMatrixArray = null;
            LastGlobalVectorArrayId = 0;
            LastGlobalVectorArray = null;
            HasGlobalVector = false;
            LastGlobalVectorId = 0;
            LastGlobalVector = Vector4.zero;
        }

        public void CopyTexture(RenderTargetIdentifier src, RenderTargetIdentifier dst)
        {
            HasShadowCopy = true;
            LastCopySrc = src;
            LastCopyDst = dst;
        }

        public void SetGlobalTexture(int nameID, RenderTargetIdentifier value)
        {
            HasGlobalTexture = true;
            LastGlobalTextureId = nameID;
            LastGlobalTextureValue = value;
        }

        public void SetGlobalMatrixArray(int nameID, Matrix4x4[] values)
        {
            LastGlobalMatrixArrayId = nameID;
            LastGlobalMatrixArray = values;
        }

        public void SetGlobalVectorArray(int nameID, Vector4[] values)
        {
            LastGlobalVectorArrayId = nameID;
            LastGlobalVectorArray = values;
        }

        public void SetGlobalVector(int nameID, Vector4 value)
        {
            HasGlobalVector = true;
            LastGlobalVectorId = nameID;
            LastGlobalVector = value;
        }

        internal void ExecuteRecordedShadowOps()
        {
            if (HasGlobalTexture && LastGlobalTextureId != 0)
                Shader.SetGlobalTexture(LastGlobalTextureId, LastGlobalTextureValue.Texture);
            if (LastGlobalMatrixArrayId != 0 && LastGlobalMatrixArray != null)
                Shader.SetGlobalMatrixArray(LastGlobalMatrixArrayId, LastGlobalMatrixArray);
            if (LastGlobalVectorArrayId != 0 && LastGlobalVectorArray != null)
                Shader.SetGlobalVectorArray(LastGlobalVectorArrayId, LastGlobalVectorArray);
            if (HasGlobalVector && LastGlobalVectorId != 0)
                Shader.SetGlobalVector(LastGlobalVectorId, LastGlobalVector);
        }
    }
}

static class BuiltInShadowReuseChecks
{
    static readonly RigidPose LeftPose = new RigidPose(new Position(-0.032, 1.6, 0.0), Orientation.Identity);
    static readonly RigidPose RightPose = new RigidPose(new Position(0.032, 1.6, 0.0), Orientation.Identity);
    static readonly EyeFrustum LeftFrustum = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.1, 1000.0);
    static readonly EyeFrustum RightFrustum = EyeProjection.FromOpenVrRaw(-0.9, 1.0, -0.95, 0.95, 0.1, 1000.0);

    static Matrix4x4[] CreateValidShadowMatrices()
    {
        var arr = new Matrix4x4[4];
        for (int c = 0; c < 4; ++c)
        {
            var m = new Matrix4x4();
            m[0, 0] = 0.02f * (c + 1);
            m[1, 1] = 0.02f * (c + 1);
            m[2, 2] = 0.01f;
            m[3, 3] = 1f;
            arr[c] = m;
        }
        return arr;
    }

    static Vector4[] CreateEnclosingCascadeSpheres()
    {
        // Enclosing world-space spheres generously covering Left & Right eye slices out to shadowDistance=80m.
        return new[]
        {
            new Vector4 { x = 0f, y = 1.6f, z = 4f, w = 20f },
            new Vector4 { x = 0f, y = 1.6f, z = 12f, w = 40f },
            new Vector4 { x = 0f, y = 1.6f, z = 25f, w = 75f },
            new Vector4 { x = 0f, y = 1.6f, z = 45f, w = 160f }
        };
    }

    static void ConfigureValidBuiltInQuality()
    {
        GraphicsSettings.currentRenderPipeline = null;
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowDistance = 80f;
        QualitySettings.shadowCascades = 4;
        QualitySettings.shadowCascade2Split = 0.33333334f;
        QualitySettings.shadowCascade4Split = new Vector3(0.06666667f, 0.2f, 0.46666667f);
        QualitySettings.shadowResolution = ShadowResolution.High;
        QualitySettings.shadowProjection = ShadowProjection.StableFit;
        SystemInfo.supportsShadows = true;
        SystemInfo.copyTextureSupport = CopyTextureSupport.Basic;
    }

    static Camera CreatePerspectiveCamera()
    {
        return new Camera
        {
            enabled = true,
            orthographic = false,
            cullingMask = -1,
            nearClipPlane = 0.1f,
            farClipPlane = 1000f,
            renderingPath = RenderingPath.DeferredShading
        };
    }

    static Light CreatePrimaryDirectionalLight()
    {
        return new Light
        {
            enabled = true,
            type = LightType.Directional,
            shadows = LightShadows.Soft,
            intensity = 1.2f,
            shadowStrength = 0.9f,
            shadowBias = 0.05f,
            shadowNormalBias = 0.4f,
            shadowNearPlane = 0.2f,
            cullingMask = -1,
            shadowCustomResolution = 2048
        };
    }

    static BuiltInShadowSourceAttachment MatchingAttachment(Camera cam, Light light, RenderTexture dst, long pairId)
    {
        int samples = dst != null && dst.antiAliasing > 0 ? dst.antiAliasing : 1;
        return new BuiltInShadowSourceAttachment(
            dst != null ? dst.width : 0,
            dst != null ? dst.height : 0,
            dst != null ? dst.format : RenderTextureFormat.Shadowmap,
            samples,
            pairId,
            light != null ? light.GetInstanceID() : 0,
            copySucceeded: true);
    }

    static UnityBuiltInShadowBackend CreateVerifiedBackend(
        Func<Camera, Light, RenderTexture, long, BuiltInShadowSourceAttachment> verifier = null)
    {
        return new UnityBuiltInShadowBackend(null, null, verifier ?? MatchingAttachment, allowReflectionFallback: true);
    }

    static void ExecuteFullEye0ShadowPass(Camera camera, Light light)
    {
        Camera.onPreRender?.Invoke(camera);
        light.ExecuteCommandBufferEvent(LightEvent.AfterShadowMap);
        light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
        light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
    }

    static void PublishValidEye0ShadowGlobals(Matrix4x4[] matrices, Vector4[] spheres)
    {
        Shader.SetGlobalMatrixArray(Shader.PropertyToID(UnityBuiltInShadowBackend.WorldToShadowProperty), matrices);
        Shader.SetGlobalVectorArray(Shader.PropertyToID(UnityBuiltInShadowBackend.ShadowSplitSpheresProperty), spheres);
        Shader.SetGlobalVector(Shader.PropertyToID(UnityBuiltInShadowBackend.ShadowSplitSqRadiiProperty),
            new Vector4 { x = 400f, y = 1600f, z = 5625f, w = 25600f });
    }

    public static void Run(Action<bool, string> check)
    {
        var savedPipeline = GraphicsSettings.currentRenderPipeline;
        var savedShadows = QualitySettings.shadows;
        var savedDistance = QualitySettings.shadowDistance;
        var savedCascades = QualitySettings.shadowCascades;
        var saved2Split = QualitySettings.shadowCascade2Split;
        var saved4Split = QualitySettings.shadowCascade4Split;
        var savedRes = QualitySettings.shadowResolution;
        var savedProj = QualitySettings.shadowProjection;
        var savedSun = RenderSettings.sun;
        var savedSupportsShadows = SystemInfo.supportsShadows;
        var savedCopySupport = SystemInfo.copyTextureSupport;
        var savedFrame = Time.frameCount;

        try
        {
            CheckConfigAndEnvOverrides(check);
            CheckEligibilityGating(check);
            CheckMidPairMutationInvalidation(check);
            CheckEye0CaptureProofsAndFailClosed(check);
            CheckNativeShadowDiscovery(check);
            CheckEndToEndReuseAndAtomicRestoration(check);
            CheckExceptionAndDestructionRestoration(check);
            CheckSceneInvalidationAndDisposeCleanup(check);
            CheckInterruptedPairs(check);
            CheckZeroAllocSteadyState(check);
            CheckOpenXrAdapterLifecycleAndZeroAlloc(check);
        }
        finally
        {
            GraphicsSettings.currentRenderPipeline = savedPipeline;
            QualitySettings.shadows = savedShadows;
            QualitySettings.shadowDistance = savedDistance;
            QualitySettings.shadowCascades = savedCascades;
            QualitySettings.shadowCascade2Split = saved2Split;
            QualitySettings.shadowCascade4Split = saved4Split;
            QualitySettings.shadowResolution = savedRes;
            QualitySettings.shadowProjection = savedProj;
            RenderSettings.sun = savedSun;
            SystemInfo.supportsShadows = savedSupportsShadows;
            SystemInfo.copyTextureSupport = savedCopySupport;
            Time.frameCount = savedFrame;
            Shader.ResetGlobalsForTest();
        }
    }

    static void CheckConfigAndEnvOverrides(Action<bool, string> check)
    {
        foreach (var profile in new[] { VrPerformanceProfile.Auto, VrPerformanceProfile.Balanced,
            VrPerformanceProfile.Performance, VrPerformanceProfile.Quality, VrPerformanceProfile.Custom, (VrPerformanceProfile)99 })
        {
            bool enabled = profile == VrPerformanceProfile.Auto || profile == VrPerformanceProfile.Balanced ||
                profile == VrPerformanceProfile.Performance;
            check(BuiltInShadowReuseConfig.Resolve(" auto ", profile, _ => null).Enabled == enabled,
                "Auto follows the preset " + profile);
            check(!BuiltInShadowReuseConfig.Resolve("False", profile, _ => null).Enabled &&
                BuiltInShadowReuseConfig.Resolve(" TRUE ", profile, _ => null).Enabled &&
                !BuiltInShadowReuseConfig.Resolve("unknown", profile, _ => null).Enabled,
                "Explicit config takes precedence and invalid config fails closed");
            check(BuiltInShadowReuseConfig.Resolve("false", profile, _ => "1").Enabled &&
                !BuiltInShadowReuseConfig.Resolve("true", profile, _ => "0").Enabled &&
                BuiltInShadowReuseConfig.Resolve("Auto", profile, _ => "bad").InvalidEnvironmentValue,
                "Numeric environment override has highest precedence");
        }

        // Default-off behavior
        var defOff = BuiltInShadowReuseConfig.Resolve(false, _ => null);
        check(!defOff.Enabled && !defOff.InvalidEnvironmentValue, "BuiltInShadowReuse defaults to off");

        var cfgOn = BuiltInShadowReuseConfig.Resolve(true, _ => null);
        check(cfgOn.Enabled && !cfgOn.InvalidEnvironmentValue, "Config opt-in enables BuiltInShadowReuse when env is unset");

        var cfgEmpty = BuiltInShadowReuseConfig.Resolve(true, _ => "");
        check(cfgEmpty.Enabled && !cfgEmpty.InvalidEnvironmentValue, "Empty env preserves config opt-in");

        // UGEVR_BUILTIN_SHADOW_REUSE=1/0 overrides
        var envOn = BuiltInShadowReuseConfig.Resolve(false, key => key == BuiltInShadowReuseConfig.EnvEnable ? "1" : null);
        check(envOn.Enabled && !envOn.InvalidEnvironmentValue, "UGEVR_BUILTIN_SHADOW_REUSE=1 overrides default off");

        var envOnTrim = BuiltInShadowReuseConfig.Resolve(false, key => key == BuiltInShadowReuseConfig.EnvEnable ? " 1 " : null);
        check(envOnTrim.Enabled && !envOnTrim.InvalidEnvironmentValue, "UGEVR_BUILTIN_SHADOW_REUSE=' 1 ' trims and enables");

        var envOff = BuiltInShadowReuseConfig.Resolve(true, key => key == BuiltInShadowReuseConfig.EnvEnable ? "0" : null);
        check(!envOff.Enabled && !envOff.InvalidEnvironmentValue, "UGEVR_BUILTIN_SHADOW_REUSE=0 overrides config on");

        // Invalid env values MUST fail closed even when configEnabled == true.
        foreach (string bad in new[] { "2", "-1", "true", "false", "yes", "no", "on", "garbage", "   " })
        {
            var resolved = BuiltInShadowReuseConfig.Resolve(true, key => key == BuiltInShadowReuseConfig.EnvEnable ? bad : null);
            check(!resolved.Enabled && resolved.InvalidEnvironmentValue,
                "Invalid UGEVR_BUILTIN_SHADOW_REUSE fails closed: '" + bad + "'");
        }

        // Disabled coordinator never touches scene events or camera/light state.
        int activeObsBefore = SceneManager.ActiveObservers;
        int unloadObsBefore = SceneManager.UnloadObservers;
        var camera = CreatePerspectiveCamera();
        using (var disabled = new BuiltInShadowReuse(BuiltInShadowReuseConfig.Disabled))
        {
            check(!disabled.IsEnabled, "Disabled coordinator reports IsEnabled == false");
            check(SceneManager.ActiveObservers == activeObsBefore && SceneManager.UnloadObservers == unloadObsBefore,
                "Disabled coordinator does not subscribe to SceneManager events");
            using (var pair = disabled.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                check(!pair.Active, "Disabled coordinator returns inactive PairLease");
                using (var eye0 = disabled.BeginEye(0, camera))
                    check(!eye0.Active && eye0.Action == BuiltInShadowReuseAction.Disabled, "Disabled Eye 0 is no-op");
                using (var eye1 = disabled.BeginEye(1, camera))
                    check(!eye1.Active && eye1.Action == BuiltInShadowReuseAction.Disabled, "Disabled Eye 1 is no-op");
            }
            check(disabled.TotalPairs == 0, "Disabled coordinator records zero pairs");
        }
    }

    static void CheckEligibilityGating(Action<bool, string> check)
    {
        ConfigureValidBuiltInQuality();
        Time.frameCount = 100;
        var camera = CreatePerspectiveCamera();
        var light = CreatePrimaryDirectionalLight();
        var lightList = new[] { light };
        RenderSettings.sun = light;

        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(
            new BuiltInShadowReuseConfig(true), backend: backend,
            findLights: () => lightList))
        {
            // 1. SRP pipeline rejected
            GraphicsSettings.currentRenderPipeline = new object();
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                check(reuse.LastFallbackReason == "srp_pipeline", "SRP pipeline is rejected");
                using (var e0 = reuse.BeginEye(0, camera))
                    check(!e0.Active && e0.Action == BuiltInShadowReuseAction.FallbackPerEye, "SRP Eye 0 falls back");
            }
            GraphicsSettings.currentRenderPipeline = null;

            // 2. Orthographic camera rejected
            camera.orthographic = true;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "orthographic_camera", "Orthographic camera rejected");
            camera.orthographic = false;

            // 3. Empty culling mask rejected
            camera.cullingMask = 0;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "empty_culling_mask", "Empty camera cullingMask rejected");
            camera.cullingMask = -1;

            // 4. Disallowed union culling rejected
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum, allowUnionCulling: false))
                check(reuse.LastFallbackReason == "union_culling_disallowed", "Disallowed union culling rejected");

            // 5. Global shadows disabled / zero distance / invalid cascades rejected
            QualitySettings.shadows = ShadowQuality.Disable;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "quality_shadows_disabled", "ShadowQuality.Disable rejected");
            QualitySettings.shadows = ShadowQuality.All;

            foreach (float badDist in new[] { 0f, -5f, float.NaN, float.PositiveInfinity })
            {
                QualitySettings.shadowDistance = badDist;
                using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                    check(reuse.LastFallbackReason == "shadow_distance_zero", "Invalid shadowDistance rejected: " + badDist);
            }
            QualitySettings.shadowDistance = 80f;

            foreach (int badCascades in new[] { 0, 3, 5 })
            {
                QualitySettings.shadowCascades = badCascades;
                using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                    check(reuse.LastFallbackReason == "invalid_cascade_configuration", "Invalid cascade count rejected: " + badCascades);
            }
            QualitySettings.shadowCascades = 4;

            // 6. Missing / disabled / inactive / non-directional / non-shadowed light rejected
            light.enabled = false;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "no_directional_shadow_light", "Disabled directional light rejected");
            light.enabled = true;

            light.gameObject.activeInHierarchy = false;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "no_directional_shadow_light", "Inactive light hierarchy rejected");
            light.gameObject.activeInHierarchy = true;

            light.type = LightType.Point;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "no_directional_shadow_light", "Point light rejected");
            light.type = LightType.Directional;

            light.shadows = LightShadows.None;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "no_directional_shadow_light", "Non-shadow-casting directional light rejected");
            light.shadows = LightShadows.Soft;

            // 7. Multiple directional shadow casters rejected (never break secondary lights)
            var secondLight = CreatePrimaryDirectionalLight();
            lightList = new[] { light, secondLight };
            reuse.InvalidateLightDiscovery();
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "multiple_directional_shadow_lights",
                    "Multiple shadow-casting directional lights rejected");
            // Second directional light WITHOUT shadows is harmless and allowed!
            secondLight.shadows = LightShadows.None;
            reuse.InvalidateLightDiscovery();
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.CachedDirectionalLight == light, "Unshadowed secondary directional light does not block primary");
            lightList = new[] { light };
            reuse.InvalidateLightDiscovery();

            // 8. Disjoint light/camera culling mask & zero shadow strength rejected
            camera.cullingMask = 1 << 0;
            light.cullingMask = 1 << 1;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "light_mask_disjoint", "Disjoint light/camera cullingMask rejected");
            camera.cullingMask = -1;
            light.cullingMask = -1;

            light.shadowStrength = 0f;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                check(reuse.LastFallbackReason == "shadow_strength_zero", "Zero shadowStrength rejected");
            light.shadowStrength = 0.9f;

            // 9. Divergent eye orientations rejected
            var oppositeRight = new RigidPose(RightPose.Position, Orientation.Yaw(Math.PI));
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, oppositeRight, RightFrustum))
                check(reuse.LastFallbackReason == "divergent_eye_orientations", "Opposite-facing eye poses rejected");

            // 10. Custom non-automatic camera.cullingMatrix is preserved and rejected
            var customMatrix = new Matrix4x4 { Marker = 777f };
            camera.cullingMatrix = customMatrix;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                using (var e0 = reuse.BeginEye(0, camera))
                    check(!e0.Active && reuse.LastFallbackReason == "custom_culling_matrix",
                        "Custom game cullingMatrix rejected");
            }
            check(!camera.AutomaticCulling && camera.cullingMatrix.Marker == 777f,
                "Custom game cullingMatrix preserved identically after refusal");
            camera.ResetCullingMatrix();
        }
    }

    static void CheckMidPairMutationInvalidation(Action<bool, string> check)
    {
        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();

        Action<string, Action<Camera, Light>, string> runMutationCase = (label, mutateBetweenEyes, expectedReason) =>
        {
            ConfigureValidBuiltInQuality();
            Shader.ResetGlobalsForTest();
            Time.frameCount = 200;
            var camera = CreatePerspectiveCamera();
            var light = CreatePrimaryDirectionalLight();
            var lights = new[] { light };
            RenderSettings.sun = light;

            using (var backend = CreateVerifiedBackend())
            using (var reuse = new BuiltInShadowReuse(
                new BuiltInShadowReuseConfig(true),
                backend: backend,
                findLights: () => lights))
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                using (var e0 = reuse.BeginEye(0, camera))
                {
                    check(e0.Active && e0.Action == BuiltInShadowReuseAction.CaptureEye0, label + ": Eye 0 armed");
                    ExecuteFullEye0ShadowPass(camera, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    e0.CompleteEye();
                }
                check(reuse.Eye0CapturesVerified == 1, label + ": Eye 0 capture verified");

                mutateBetweenEyes(camera, light);

                using (var e1 = reuse.BeginEye(1, camera))
                {
                    check(!e1.Active && e1.Action == BuiltInShadowReuseAction.FallbackPerEye,
                        label + ": Eye 1 refused reuse");
                    check(reuse.LastFallbackReason == expectedReason,
                        label + ": expected reason " + expectedReason + ", got " + reuse.LastFallbackReason);
                    check(light.shadows == LightShadows.Soft || expectedReason == "light_invalidated",
                        label + ": light.shadows untouched");
                    check(light.TotalAttachedBuffers == 0, label + ": no buffers attached on refused Eye 1");
                }
                check(reuse.Eye1ReusesCompleted == 0, label + ": Eye 1 reuse count remained 0");
            }
        };

        runMutationCase("position", (c, l) => l.transform.position = new Vector3(1, 2, 3), "fingerprint_mutated");
        runMutationCase("shadowResolution", (c, l) => l.shadowResolution = LightShadowResolution.Low, "fingerprint_mutated");
        runMutationCase("customResolution", (c, l) => l.shadowCustomResolution = 512, "fingerprint_mutated");
        runMutationCase("qualityResolution", (c, l) => QualitySettings.shadowResolution = ShadowResolution.Low, "fingerprint_mutated");
        runMutationCase("qualityProjection", (c, l) => QualitySettings.shadowProjection = ShadowProjection.CloseFit, "fingerprint_mutated");
        runMutationCase("qualityDisabled", (c, l) => QualitySettings.shadows = ShadowQuality.Disable, "quality_shadows_disabled");
        runMutationCase("cascadeSplits", (c, l) => QualitySettings.shadowCascade4Split = new Vector3(.1f, .3f, .6f), "fingerprint_mutated");
        runMutationCase("casterDistances", (c, l) => l.layerShadowCullDistances[7] = 3, "light_shadow_state_changed");
        runMutationCase("lightInactive", (c, l) => l.gameObject.activeInHierarchy = false, "light_invalidated");
        runMutationCase("cameraDisabled", (c, l) => c.enabled = false, "camera_changed");
        runMutationCase("cameraDestroyed", (c, l) => UnityEngine.Object.Destroy(c), "camera_changed");
        runMutationCase("rotation", (c, l) => l.transform.rotation = new Quaternion(0, 0.25f, 0, 0.9682458f), "fingerprint_mutated");
        runMutationCase("shadowBias", (c, l) => l.shadowBias = 0.08f, "fingerprint_mutated");
        runMutationCase("shadowNormalBias", (c, l) => l.shadowNormalBias = 0.6f, "fingerprint_mutated");
        runMutationCase("shadowNearPlane", (c, l) => l.shadowNearPlane = 0.5f, "fingerprint_mutated");
        runMutationCase("shadowStrength", (c, l) => l.shadowStrength = 0.5f, "fingerprint_mutated");
        runMutationCase("lightCullingMask", (c, l) => l.cullingMask = 0x0F, "fingerprint_mutated");
        runMutationCase("cameraCullingMask", (c, l) => c.cullingMask = 0x0F, "culling_mask_mutated");
        runMutationCase("cascades", (c, l) => QualitySettings.shadowCascades = 2, "shadow_settings_mutated");
        runMutationCase("shadowDistance", (c, l) => QualitySettings.shadowDistance = 50f, "shadow_settings_mutated");
        runMutationCase("frameMismatch", (c, l) => Time.frameCount++, "frame_mismatch");
        runMutationCase("sunSwap", (c, l) => RenderSettings.sun = CreatePrimaryDirectionalLight(), "sun_changed");
        runMutationCase("pipelineSwap", (c, l) => GraphicsSettings.currentRenderPipeline = new object(), "srp_pipeline");
        runMutationCase("lightDisabled", (c, l) => l.enabled = false, "light_invalidated");
    }

    static void CheckEye0CaptureProofsAndFailClosed(Action<bool, string> check)
    {
        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();

        // 1. Unknown shadowmap resolution (shadowCustomResolution == 0) fails closed before arming Eye 0.
        // 0. Default UnityBuiltInShadowBackend without a source attachment verifier MUST fail closed (P1 #7).
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 299;
        var unverifiedCam = CreatePerspectiveCamera();
        var unverifiedLight = CreatePrimaryDirectionalLight();
        RenderSettings.sun = unverifiedLight;
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), findLights: () => new[] { unverifiedLight }))
        using (reuse.BeginPair(unverifiedCam, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, unverifiedCam))
                check(!e0.Active && reuse.LastFallbackReason == "source_attachment_unverified",
                    "Default backend refuses reuse when source shadowmap attachment cannot be verified");
        }

        // 0b. Incompatible source attachment dimensions/format/sampleCount or failed copy refuses reuse (P1 #7).
        using (var mismatchBackend = CreateVerifiedBackend((c, l, dst, pid) =>
            new BuiltInShadowSourceAttachment(dst.width / 2, dst.height, dst.format, 1, pid, l.GetInstanceID(), true)))
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: mismatchBackend,
            findLights: () => new[] { unverifiedLight }))
        using (reuse.BeginPair(unverifiedCam, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, unverifiedCam))
            {
                check(e0.Active, "Eye 0 armed for attachment mismatch check");
                ExecuteFullEye0ShadowPass(unverifiedCam, unverifiedLight);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                check(!e0.CompleteEye(), "Incompatible source shadowmap dimensions fail Eye 0 commit");
            }
            check(reuse.Eye0CapturesVerified == 0 && reuse.LastFallbackReason == "source_attachment_incompatible",
                "Incompatible source attachment fails closed with source_attachment_incompatible");
        }

        // 0c. Path that skips BeforeScreenspaceMask/AfterScreenspaceMask refuses reuse on Eye 0 probe (P1 #5).
        Shader.ResetGlobalsForTest();
        using (var verifiedBackend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: verifiedBackend,
            findLights: () => new[] { unverifiedLight }))
        using (reuse.BeginPair(unverifiedCam, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, unverifiedCam))
            {
                Camera.onPreRender?.Invoke(unverifiedCam);
                unverifiedLight.ExecuteCommandBufferEvent(LightEvent.AfterShadowMap);
                // Intentionally skip BeforeScreenspaceMask / AfterScreenspaceMask
                PublishValidEye0ShadowGlobals(matrices, spheres);
                check(!e0.CompleteEye(), "Missing screenspace mask execution fails Eye 0 commit");
            }
            check(reuse.Eye0CapturesVerified == 0 && reuse.LastFallbackReason == "eye0_screenspace_mask_not_executed",
                "Path skipping screenspace shadow mask refuses Eye 1 reuse cleanly");
        }

        // 1. Unknown shadowmap resolution (customRes=0) fails closed.
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 300;
        var camera = CreatePerspectiveCamera();
        var light = CreatePrimaryDirectionalLight();
        light.shadowCustomResolution = 0;
        RenderSettings.sun = light;
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
                check(!e0.Active && reuse.LastFallbackReason == "shadow_map_resolution_unknown",
                    "Unknown shadowmap resolution (customRes=0) fails closed cleanly");
            check(camera.AutomaticCulling && light.TotalAttachedBuffers == 0,
                "Failed Eye 0 arm leaves camera & light completely clean");
            using (var e1 = reuse.BeginEye(1, camera))
                check(!e1.Active && reuse.LastFallbackReason == "eye0_capture_not_verified",
                    "Eye 1 refuses reuse when Eye 0 did not arm");
        }

        // 2. Unity 2017.4 (no layerShadowCullDistances) fails closed without setting light.shadows = None.
        light.shadowCustomResolution = 2048;
        using (var noLayerBackend = new UnityBuiltInShadowBackend(null, null, MatchingAttachment, allowReflectionFallback: false))
        using (var reuse = new BuiltInShadowReuse(
            new BuiltInShadowReuseConfig(true),
            backend: noLayerBackend,
            findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            check(!noLayerBackend.HasLayerCullSuppression, "Simulated Unity 2017.4 backend lacks layerShadowCullDistances");
            using (var e0 = reuse.BeginEye(0, camera))
                check(!e0.Active && reuse.LastFallbackReason == "generation_only_suppression_unavailable",
                    "Missing generation-only suppression fails closed");
            using (var e1 = reuse.BeginEye(1, camera))
                check(!e1.Active && light.shadows == LightShadows.Soft,
                    "Eye 1 refuses reuse and preserves light.shadows when generation-only suppression is unavailable");
        }

        // 3. Eye 0 Camera.onPreRender never fired -> fails closed.
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                check(e0.Active, "Eye 0 armed");
                // Intentionally skip Camera.onPreRender
                light.ExecuteCommandBufferEvent(LightEvent.AfterShadowMap);
                light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                e0.CompleteEye();
            }
            check(reuse.Eye0CapturesVerified == 0 && reuse.LastFallbackReason == "eye0_render_unobserved",
                "Unobserved Eye 0 render fails closed");
            using (var e1 = reuse.BeginEye(1, camera))
                check(!e1.Active, "Eye 1 refuses reuse after unobserved Eye 0");
        }

        // 4. Eye 0 AfterShadowMap never executed -> fails closed.
        Shader.ResetGlobalsForTest();
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                Camera.onPreRender?.Invoke(camera);
                // Intentionally skip AfterShadowMap command execution
                light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                e0.CompleteEye();
            }
            check(reuse.Eye0CapturesVerified == 0 && reuse.LastFallbackReason == "eye0_shadow_pass_not_executed",
                "Missing AfterShadowMap execution proof fails closed");
            using (var e1 = reuse.BeginEye(1, camera))
                check(!e1.Active, "Eye 1 refuses reuse when AfterShadowMap never executed");
        }

        // 5. Missing unity_WorldToShadow matrices (stock Built-in C++ internal cbuffer behavior) -> fails closed.
        Shader.ResetGlobalsForTest();
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                ExecuteFullEye0ShadowPass(camera, light);
                // Do not publish unity_WorldToShadow
                e0.CompleteEye();
            }
            check(reuse.Eye0CapturesVerified == 0 && reuse.LastFallbackReason == "shadow_matrices_unavailable",
                "Unavailable unity_WorldToShadow fails closed");
        }

        // 6. Cascade spheres that do NOT enclose planned stereo union cascades -> fails closed.
        Shader.ResetGlobalsForTest();
        var tinySpheres = new[]
        {
            new Vector4 { x = 0, y = 0, z = 0, w = 0.01f },
            new Vector4 { x = 0, y = 0, z = 0, w = 0.01f },
            new Vector4 { x = 0, y = 0, z = 0, w = 0.01f },
            new Vector4 { x = 0, y = 0, z = 0, w = 0.01f }
        };
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                ExecuteFullEye0ShadowPass(camera, light);
                PublishValidEye0ShadowGlobals(matrices, tinySpheres);
                e0.CompleteEye();
            }
            check(reuse.Eye0CapturesVerified == 0 && reuse.LastFallbackReason == "cascade_coverage_insufficient",
                "Insufficient cascade sphere coverage fails closed");
        }
    }

    static void CheckEndToEndReuseAndAtomicRestoration(Action<bool, string> check)
    {
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 400;

        var camera = CreatePerspectiveCamera();
        var light = CreatePrimaryDirectionalLight();
        var originalLayerDistances = new float[32];
        originalLayerDistances[3] = 42.5f;
        light.layerShadowCullDistances = originalLayerDistances;
        RenderSettings.sun = light;

        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();
        var sentinelPropId = Shader.PropertyToID(UnityBuiltInShadowBackend.CapturedShadowMapProperty);
        var shadowMapPropId = Shader.PropertyToID(UnityBuiltInShadowBackend.ShadowMapTextureProperty);
        var priorSentinel = new Texture();
        var priorShadowMap = new Texture();
        Shader.SetGlobalTexture(sentinelPropId, priorSentinel);
        Shader.SetGlobalTexture(shadowMapPropId, priorShadowMap);

        var activeLights = new List<Light> { light };
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(
            new BuiltInShadowReuseConfig(true),
            backend: backend,
            findLights: () => activeLights.ToArray()))
        {
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                // Eye 0: widens cullingMatrix, attaches AfterShadowMap + mask probe buffers, verifies proof
                using (var e0 = reuse.BeginEye(0, camera))
                {
                    check(e0.Active && e0.Action == BuiltInShadowReuseAction.CaptureEye0, "Eye 0 authorized for capture");
                    check(!camera.AutomaticCulling, "Eye 0 widened camera.cullingMatrix to stereo union");
                    check(light.GetAttached(LightEvent.AfterShadowMap) != null, "Eye 0 attached AfterShadowMap CommandBuffer");
                    check(light.shadows == LightShadows.Soft, "Eye 0 preserves light.shadows");

                    ExecuteFullEye0ShadowPass(camera, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    check(e0.CompleteEye(), "Eye 0 commit verified");
                }

                // Exact restoration after Eye 0
                check(camera.AutomaticCulling, "Eye 0 restored automatic camera.cullingMatrix");
                check(light.TotalAttachedBuffers == 0, "Eye 0 detached all CommandBuffers");
                check(ReferenceEquals(Shader.GetGlobalTexture(sentinelPropId), priorSentinel),
                    "Eye 0 restored prior sentinel global texture");
                check(reuse.Eye0CapturesVerified == 1, "Eye 0 capture verified");

                // Eye 1: generation-only suppression + BeforeScreenspaceMask rebind (NEVER light.shadows = None!)
                using (var e1 = reuse.BeginEye(1, camera))
                {
                    check(e1.Active && e1.Action == BuiltInShadowReuseAction.ReuseEye1, "Eye 1 authorized for reuse");
                    check(light.shadows == LightShadows.Soft,
                        "Eye 1 NEVER sets light.shadows = LightShadows.None (keeps SHADOWS_SCREEN active)");
                    check(light.shadowCustomResolution == UnityBuiltInShadowBackend.MinSuppressedShadowResolution,
                        "Eye 1 sets minimal shadowCustomResolution for dummy shadow pass");
                    check(light.layerShadowCullDistances[0] == UnityBuiltInShadowBackend.SuppressedLayerShadowDistance,
                        "Eye 1 suppresses caster rasterization via layerShadowCullDistances");

                    var rebindCmd = light.GetAttached(LightEvent.BeforeScreenspaceMask);
                    var cleanupCmd = light.GetAttached(LightEvent.AfterScreenspaceMask);
                    check(rebindCmd != null && cleanupCmd != null,
                        "Eye 1 attached BeforeScreenspaceMask rebind and AfterScreenspaceMask cleanup CommandBuffers");
                    check(ReferenceEquals(rebindCmd.LastGlobalTextureValue.Texture, backend.CapturedShadowMap),
                        "Eye 1 BeforeScreenspaceMask binds persistent captured Eye 0 shadowmap");

                    Camera.onPreRender?.Invoke(camera);
                    light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                    check(ReferenceEquals(Shader.GetGlobalTexture(shadowMapPropId), backend.CapturedShadowMap),
                        "Executing BeforeScreenspaceMask binds captured shadowmap to _ShadowMapTexture");
                    light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                    check(ReferenceEquals(Shader.GetGlobalTexture(shadowMapPropId), priorShadowMap),
                        "Executing AfterScreenspaceMask restores prior _ShadowMapTexture global");
                    check(e1.CompleteEye(), "Eye 1 verified both replacement events");
                }

                // Exact atomic restoration after Eye 1
                check(light.TotalAttachedBuffers == 0, "Eye 1 detached all CommandBuffers");
                check(light.shadows == LightShadows.Soft, "Eye 1 preserved light.shadows");
                check(light.shadowCustomResolution == 2048, "Eye 1 restored original shadowCustomResolution");
                check(light.layerShadowCullDistances[3] == 42.5f && light.layerShadowCullDistances[0] == 0f,
                    "Eye 1 restored original layerShadowCullDistances values");
                check(ReferenceEquals(Shader.GetGlobalTexture(shadowMapPropId), priorShadowMap),
                    "Eye 1 EndEye1Reuse preserves restored _ShadowMapTexture global");
                check(reuse.Eye1ReusesCompleted == 1 && !backend.HasCapturedSnapshot,
                    "Eye 1 reuse completed and capture invalidated after pair");
            }

            // P1 #5 regression: Eye 1 skipping replacement events MUST return false from CompleteEye()
            // and NEVER increment Eye1ReusesCompleted!
            Time.frameCount = 401;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                using (var e0 = reuse.BeginEye(0, camera))
                {
                    ExecuteFullEye0ShadowPass(camera, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    e0.CompleteEye();
                }
                using (var e1 = reuse.BeginEye(1, camera))
                {
                    check(e1.Active, "Eye 1 armed for missing-screenspace-mask test");
                    // Intentionally do NOT execute BeforeScreenspaceMask / AfterScreenspaceMask
                    check(!e1.CompleteEye(), "Missing Eye 1 screenspace mask events fail CompleteEye()");
                }
                check(reuse.Eye1ReusesCompleted == 1 && reuse.LastFallbackReason == "eye1_screenspace_mask_not_executed",
                    "Unverified Eye 1 reuse is never counted as completed");
            }

            // P1 #6 regression: Runtime change to layerShadowCullDistances between frames is preserved (never reverted to stale cache).
            Time.frameCount = 402;
            var updatedLayerDistances = new float[32];
            updatedLayerDistances[5] = 77.25f;
            light.layerShadowCullDistances = updatedLayerDistances;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                using (var e0 = reuse.BeginEye(0, camera))
                {
                    ExecuteFullEye0ShadowPass(camera, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    e0.CompleteEye();
                }
                using (var e1 = reuse.BeginEye(1, camera))
                {
                    Camera.onPreRender?.Invoke(camera);
                    light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                    light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                    e1.CompleteEye();
                }
                check(light.layerShadowCullDistances[5] == 77.25f && light.layerShadowCullDistances[3] == 0f,
                    "Updated layerShadowCullDistances are snapshotted fresh and never reverted to stale earlier settings");
            }

            // P1 #6 regression: Newly enabled second shadow-casting directional light while original sun stays active
            // MUST be detected before Eye 1 reuse without requiring scene change or sun swap!
            Time.frameCount = 403;
            var secondLight = CreatePrimaryDirectionalLight();
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                using (var e0 = reuse.BeginEye(0, camera))
                {
                    ExecuteFullEye0ShadowPass(camera, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    e0.CompleteEye();
                }
                activeLights.Add(secondLight);
                using (var e1 = reuse.BeginEye(1, camera))
                    check(!e1.Active && reuse.LastFallbackReason == "multiple_directional_shadow_lights",
                        "Newly enabled second directional light is detected before Eye 1 reuse");
            }
        }
    }

    static void CheckExceptionAndDestructionRestoration(Action<bool, string> check)
    {
        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();

        // 1. Exception mid-Eye-0: exact restoration & Eye 1 refuses reuse.
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 500;
        var camera = CreatePerspectiveCamera();
        var light = CreatePrimaryDirectionalLight();
        RenderSettings.sun = light;

        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            bool caught = false;
            try
            {
                using (var e0 = reuse.BeginEye(0, camera))
                {
                    check(e0.Active && !camera.AutomaticCulling && light.TotalAttachedBuffers == 3,
                        "Mid-Eye-0 exception setup active");
                    throw new InvalidOperationException("Simulated Eye 0 render failure");
                }
            }
            catch (InvalidOperationException) { caught = true; }

            check(caught, "Eye 0 exception propagated");
            check(camera.AutomaticCulling, "Eye 0 exception restored automatic cullingMatrix");
            check(light.TotalAttachedBuffers == 0, "Eye 0 exception detached all Eye 0 CommandBuffers");
            check(reuse.LastFallbackReason == "eye0_aborted", "Eye 0 exception recorded eye0_aborted");

            using (var e1 = reuse.BeginEye(1, camera))
                check(!e1.Active && reuse.LastFallbackReason == "eye0_capture_not_verified",
                    "Eye 1 refuses reuse after Eye 0 exception");
        }

        // 2. Exception mid-Eye-1: exact restoration of light resolution, layer distances, and command buffers.
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 501;
        var origDistances = new float[32];
        origDistances[7] = 99f;
        light.layerShadowCullDistances = origDistances;
        light.shadowCustomResolution = 2048;

        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                ExecuteFullEye0ShadowPass(camera, light);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                e0.CompleteEye();
            }

            bool caught = false;
            try
            {
                using (var e1 = reuse.BeginEye(1, camera))
                {
                    check(e1.Active && light.shadowCustomResolution == 64 && light.TotalAttachedBuffers == 2,
                        "Mid-Eye-1 exception setup active");
                    throw new ApplicationException("Simulated Eye 1 render failure");
                }
            }
            catch (ApplicationException) { caught = true; }

            check(caught, "Eye 1 exception propagated");
            check(light.TotalAttachedBuffers == 0, "Eye 1 exception detached all CommandBuffers");
            check(light.shadowCustomResolution == 2048, "Eye 1 exception restored shadowCustomResolution");
            check(light.layerShadowCullDistances[7] == 99f && light.layerShadowCullDistances[0] == 0f,
                "Eye 1 exception restored layerShadowCullDistances");
            check(light.shadows == LightShadows.Soft, "Eye 1 exception preserved light.shadows");
            check(reuse.Eye1ReusesCompleted == 0 && reuse.LastFallbackReason == "eye1_aborted",
                "Eye 1 exception did not count as completed reuse");
        }

        // 3. Mid-frame Light destruction during Eye 0: unwinds without throwing & refuses Eye 1.
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 502;
        var doomedEye0Light = CreatePrimaryDirectionalLight();
        RenderSettings.sun = doomedEye0Light;
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { doomedEye0Light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                ExecuteFullEye0ShadowPass(camera, doomedEye0Light);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                UnityEngine.Object.Destroy(doomedEye0Light);
                e0.CompleteEye();
            }
            check(camera.AutomaticCulling, "Mid-Eye-0 light destruction still restored camera.cullingMatrix");
            check(reuse.Eye0CapturesVerified == 0, "Mid-Eye-0 light destruction refused capture commit");
            using (var e1 = reuse.BeginEye(1, camera))
                check(!e1.Active, "Eye 1 refuses reuse after mid-Eye-0 light destruction");
        }

        // 4. Mid-frame Light destruction during Eye 1: unwinds cleanly without throwing.
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 503;
        var doomedEye1Light = CreatePrimaryDirectionalLight();
        RenderSettings.sun = doomedEye1Light;
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(
            new BuiltInShadowReuseConfig(true),
            backend: backend,
            findLights: () => new[] { doomedEye1Light }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            using (var e0 = reuse.BeginEye(0, camera))
            {
                ExecuteFullEye0ShadowPass(camera, doomedEye1Light);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                e0.CompleteEye();
            }

            using (var e1 = reuse.BeginEye(1, camera))
            {
                check(e1.Active, "Eye 1 armed before mid-Eye-1 light destruction");
                UnityEngine.Object.Destroy(doomedEye1Light);
                e1.CompleteEye();
            }
            check(!reuse.IsEyeScopeActive && !backend.Eye1CommandsAttached && !backend.HasCapturedSnapshot,
                "Mid-Eye-1 light destruction unwound cleanly without throwing");
        }

        // 5. RemoveCommandBuffer throwing falls back to clearing the CommandBuffer inertly.
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 504;
        var throwingLight = CreatePrimaryDirectionalLight();
        throwingLight.ThrowOnRemoveCommandBuffer = true;
        RenderSettings.sun = throwingLight;
        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => new[] { throwingLight }))
        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
        {
            CommandBuffer attachedCmd;
            using (var e0 = reuse.BeginEye(0, camera))
            {
                attachedCmd = throwingLight.GetAttached(LightEvent.AfterShadowMap);
                ExecuteFullEye0ShadowPass(camera, throwingLight);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                e0.CompleteEye();
            }
            check(attachedCmd != null && !attachedCmd.HasGlobalTexture && !attachedCmd.HasShadowCopy && camera.AutomaticCulling,
                "Throwing RemoveCommandBuffer clears command buffer and still restores camera state");
            check(!backend.IsReady, "A buffer with uncertain ownership is never reused");
            throwingLight.ThrowOnRemoveCommandBuffer = false;
            reuse.InvalidateActiveCapture();
            check(throwingLight.TotalAttachedBuffers == 0, "Invalidation retries removal after transient failure");
        }
    }

    static void CheckSceneInvalidationAndDisposeCleanup(Action<bool, string> check)
    {
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 600;

        int activeBefore = SceneManager.ActiveObservers;
        int unloadBefore = SceneManager.UnloadObservers;

        var camera = CreatePerspectiveCamera();
        var lightA = CreatePrimaryDirectionalLight();
        var lightB = CreatePrimaryDirectionalLight();
        var activeLights = new[] { lightA };
        RenderSettings.sun = lightA;

        using var backend = CreateVerifiedBackend();
        var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend: backend, findLights: () => activeLights);
        check(SceneManager.ActiveObservers == activeBefore + 1 && SceneManager.UnloadObservers == unloadBefore + 1,
            "Enabled BuiltInShadowReuse subscribes to SceneManager events");

        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            check(reuse.CachedDirectionalLight == lightA, "Cached initial directional light");

        // Scene change invalidates cached light discovery.
        activeLights = new[] { lightB };
        RenderSettings.sun = lightB;
        SceneManager.ChangeActive(new Scene { handle = 1 }, new Scene { handle = 2 });
        check(reuse.CachedDirectionalLight == null, "SceneManager.activeSceneChanged invalidated cached light");

        using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            check(reuse.CachedDirectionalLight == lightB, "Rediscovered new scene's directional light");

        SceneManager.Unload(new Scene { handle = 2 });
        check(reuse.CachedDirectionalLight == null, "SceneManager.sceneUnloaded invalidated cached light");

        reuse.Dispose();
        check(SceneManager.ActiveObservers == activeBefore && SceneManager.UnloadObservers == unloadBefore,
            "Dispose unsubscribes all SceneManager observers");
    }

    static void CheckInterruptedPairs(Action<bool, string> check)
    {
        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();
        foreach (string interruption in new[] { "pause", "load", "unload", "dispose", "backend", "foreign",
            "camera", "mutation", "distances", "resolution", "lostTexture" })
        {
            ConfigureValidBuiltInQuality();
            Shader.ResetGlobalsForTest();
            var camera = CreatePerspectiveCamera();
            var light = CreatePrimaryDirectionalLight();
            light.layerShadowCullDistances[8] = 15;
            var lights = new[] { light };
            RenderSettings.sun = light;
            using var backend = CreateVerifiedBackend();
            using var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend, findLights: () => lights);
            using var pair = reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum);
            using (var left = reuse.BeginEye(0, camera))
            {
                check(left.Active, "Capture armed before " + interruption);
                if (interruption == "load")
                {
                    SceneManager.Load(new Scene { handle = 8 });
                    check(!left.CompleteEye() && camera.AutomaticCulling && light.TotalAttachedBuffers == 0,
                        "Additive scene load immediately detaches capture and restores the matrix");
                    continue;
                }
                ExecuteFullEye0ShadowPass(camera, light);
                PublishValidEye0ShadowGlobals(matrices, spheres);
                check(left.CompleteEye() && left.CompleteEye() && reuse.Eye0CapturesVerified == 1,
                    "Duplicate completion cannot publish two captures");
            }

            using var right = reuse.BeginEye(1, camera);
            check(right.Active && light.TotalAttachedBuffers == 2, "Reuse armed before " + interruption);
            Camera.onPreRender?.Invoke(camera);
            light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
            light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
            switch (interruption)
            {
                case "pause": reuse.InvalidateActiveCapture(); break;
                case "unload": SceneManager.Unload(new Scene { handle = 8 }); break;
                case "dispose": reuse.Dispose(); break;
                case "backend": backend.Dispose(); break;
                case "foreign": Camera.onPreRender?.Invoke(new Camera()); break;
                case "camera": UnityEngine.Object.Destroy(camera); break;
                case "mutation": light.shadowBias += 0.01f; break;
                case "distances": light.layerShadowCullDistances[7] = 123; break;
                case "resolution": light.shadowCustomResolution = 1024; break;
                case "lostTexture": backend.CapturedShadowMap.Release(); break;
            }
            if (interruption == "pause" || interruption == "unload" || interruption == "dispose" ||
                interruption == "backend" || interruption == "foreign")
                check(light.TotalAttachedBuffers == 0 && light.shadowCustomResolution == 2048,
                    "Cleanup is immediate before lease disposal on " + interruption);
            check(!right.CompleteEye() && reuse.Eye1ReusesCompleted == 0 && !backend.HasCapturedSnapshot,
                "Invalidated reuse requests a normal second eye on " + interruption);
            check(light.TotalAttachedBuffers == 0 && light.layerShadowCullDistances[8] == 15 &&
                light.layerShadowCullDistances[7] == (interruption == "distances" ? 123 : 0) &&
                light.shadowCustomResolution == (interruption == "resolution" ? 1024 : 2048),
                "No dangling commands or overwritten game changes after " + interruption);
            if (interruption == "pause")
            {
                using var resumed = reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum);
                using var next = reuse.BeginEye(0, camera);
                pair.Dispose();
                right.Dispose();
                check(next.Active && light.TotalAttachedBuffers == 3, "Stale leases cannot detach a resumed pair");
                backend.Dispose();
                check(light.TotalAttachedBuffers == 0, "Direct backend disposal detaches the capture buffers");
            }
        }
    }

    // Exercise the real wrapper and Unity command path with deterministic
    // native entry points. The WARP contract covers the underlying D3D calls.
    sealed unsafe class ShadowPlugin
    {
        static readonly IntPtr callback = new IntPtr(42);
        IntPtr token;
        long sequence;
        bool executed;
        D3D11BuiltInShadowBridge.Receipt receipt;
        internal int Width = 2048, Height = 1024, Format = 44;
        internal bool WrongPair, WrongLight, SkipEvent, RefuseCopy, InvalidSource, ReplaceTarget;
        int targetId = 2;
        internal int Probes, Copies, Cancellations;
        internal RenderTexture Target;

        internal D3D11BuiltInShadowBridge Create()
        {
            return new D3D11BuiltInShadowBridge(callback, Queue, Read, t => new IntPtr(1),
                t => { Target = t; return new IntPtr(targetId); });
        }

        IntPtr Queue(IntPtr anchor, IntPtr destination, long pairId, int lightId)
        {
            if (token != IntPtr.Zero || anchor != new IntPtr(1)) return IntPtr.Zero;
            if (destination == IntPtr.Zero) { ++Probes; Target = null; }
            else ++Copies;
            receipt = new D3D11BuiltInShadowBridge.Receipt
            {
                PairId = WrongPair ? pairId - 1 : pairId,
                LightInstanceId = WrongLight ? lightId + 1 : lightId
            };
            executed = false;
            return token = new IntPtr(++sequence);
        }

        internal void Execute(CommandBuffer command)
        {
            if (SkipEvent || command == null || command.HasShadowCopy || command.Callback != callback ||
                command.EventId != 1 || command.LastData != token || token == IntPtr.Zero) return;
            executed = true;
            receipt.ObservedWidth = Width;
            receipt.ObservedHeight = Height;
            receipt.ObservedFormat = Format;
            receipt.ValidSource = InvalidSource ? 0 : 1;
            receipt.CopySucceeded = !InvalidSource && !RefuseCopy && Target != null && Target.width == Width &&
                Target.height == Height && Target.depth == receipt.DepthBits ? 1 : 0;
            if (ReplaceTarget) ++targetId;
        }

        int Read(IntPtr request, D3D11BuiltInShadowBridge.Receipt* output)
        {
            if (request != token || token == IntPtr.Zero) return -1;
            if (output == null) { ++Cancellations; token = IntPtr.Zero; return -1; }
            if (!executed) return 0;
            *output = receipt;
            token = IntPtr.Zero;
            return 1;
        }
    }

    static void CheckNativeShadowDiscovery(Action<bool, string> check)
    {
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        PublishValidEye0ShadowGlobals(CreateValidShadowMatrices(), CreateEnclosingCascadeSpheres());
        var camera = CreatePerspectiveCamera();
        var light = CreatePrimaryDirectionalLight();
        light.shadowCustomResolution = 0;
        RenderSettings.sun = light;
        var lights = new[] { light };
        var plugin = new ShadowPlugin();
        using var backend = new UnityBuiltInShadowBackend(null, null, nativeBridge: plugin.Create());
        using var reuse = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), backend, findLights: () => lights);
        bool verified = false, armed = false, reused = false, clean = true;
        int attached = 0;
        Action<int> run = frame =>
        {
            Time.frameCount = frame;
            using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
            {
                using (var eye = reuse.BeginEye(0, camera))
                {
                    attached = light.commandBufferCount;
                    Camera.onPreRender?.Invoke(camera);
                    plugin.Execute(light.GetAttached(LightEvent.AfterShadowMap));
                    light.ExecuteCommandBufferEvent(LightEvent.AfterShadowMap);
                    light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                    light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                    verified = eye.Active && eye.CompleteEye();
                }
                using (var eye = reuse.BeginEye(1, camera))
                {
                    armed = eye.Active;
                    Camera.onPreRender?.Invoke(camera);
                    light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                    light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                    reused = armed && eye.CompleteEye();
                }
            }
            clean &= light.commandBufferCount == 0 && light.shadowCustomResolution == 0 &&
                light.layerShadowCullDistances[0] == 0 && camera.AutomaticCulling && !backend.HasCapturedSnapshot;
        };

        run(0);
        var first = backend.CapturedShadowMap;
        check(attached == 1 && plugin.Probes == 1 && plugin.Copies == 0 && !verified && !armed &&
            light.LayerCullWrites == 0 && first != null && first.width == 2048 && first.height == 1024 && first.depth == 24,
            "Automatic resolution probes only AfterShadowMap and allocates the observed rectangular D24 target");
        run(1);
        check(attached == 3 && verified && reused && plugin.Target == first && plugin.Copies == 1,
            "A verified native copy enables Eye 1 on the next pair");
        plugin.Width = plugin.Height = 1024;
        run(2);
        check(!verified && !armed && !first.IsCreated() && backend.CapturedShadowMap.width == 1024,
            "A changed size rejects the stale pair and supplies the next resolution");
        run(3);
        check(reused && plugin.Target.width == 1024 && plugin.Target.height == 1024, "Reuse resumes after resizing");
        plugin.Format = 39;
        run(4);
        check(!armed && backend.CapturedShadowMap.depth == 32, "A format change selects a D32 shadow map");
        run(5);
        check(reused, "D32 shadows can be reused");
        plugin.Format = 40;
        run(6);
        check(!armed, "A compatible format change still invalidates the current pair");
        plugin.Format = 53;
        run(7);
        check(!armed && backend.CapturedShadowMap.depth == 16, "D16 discovery selects 16-bit depth");
        run(8);
        check(reused, "Reuse resumes with 16-bit depth");
        plugin.WrongPair = true;
        run(9);
        check(!armed, "A stale pair receipt cannot arm Eye 1");
        plugin.WrongPair = false;
        plugin.WrongLight = true;
        run(10);
        check(!armed, "A foreign light receipt cannot arm Eye 1");
        plugin.WrongLight = false;
        plugin.SkipEvent = true;
        run(11);
        check(!armed && plugin.Cancellations == 1, "Pending events are cancelled even when all sentinels ran");
        plugin.SkipEvent = false;
        plugin.RefuseCopy = true;
        run(12);
        check(!armed, "A failed native copy cannot arm Eye 1");
        plugin.RefuseCopy = false;
        plugin.InvalidSource = true;
        plugin.Width = 512;
        run(13);
        check(!armed && backend.CapturedShadowMap.width == 1024, "Invalid sources cannot resize the target");
        plugin.InvalidSource = false;
        plugin.Width = 1024;
        light.ThrowOnAddCommandBuffer = true;
        run(14);
        check(!armed && plugin.Cancellations == 2 && clean, "Failed attachment cancels the queued native token");
        light.ThrowOnAddCommandBuffer = false;
        plugin.ReplaceTarget = true;
        run(15);
        check(verified && !armed, "A recreated native destination invalidates the copy before Eye 1 suppression");
        plugin.ReplaceTarget = false;
        run(16);
        long before = reuse.Eye1ReusesCompleted;
        NoAllocations.OnCurrentThread(check, 1000, run, start: 100);
        check(reuse.Eye1ReusesCompleted - before == 1000 && clean && plugin.Probes == 1,
            "All 1,000 native shadow pairs restored automatic resolution, culling and light state");
    }

    static void CheckZeroAllocSteadyState(Action<bool, string> check)
    {
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();

        var camera = CreatePerspectiveCamera();
        var light = CreatePrimaryDirectionalLight();
        var lights = new[] { light };
        RenderSettings.sun = light;

        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();
        PublishValidEye0ShadowGlobals(matrices, spheres);

        int scans = 0;
        using (var stock = new BuiltInShadowReuse(new BuiltInShadowReuseConfig(true), findLights: () => { ++scans; return lights; }))
        {
            Action<int> refused = _ =>
            {
                using (stock.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                using (stock.BeginEye(0, camera)) { }
            };
            refused(0);
            NoAllocations.OnCurrentThread(check, 1000, refused);
            check(scans == 0 && camera.CullingWrites == 0, "Unverified stock backend avoids scans and matrix writes");
        }

        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(
            new BuiltInShadowReuseConfig(true),
            backend: backend,
            findLights: () => lights))
        {
            Action<int> runPair = frame =>
            {
                Time.frameCount = frame;
                using (reuse.BeginPair(camera, LeftPose, LeftFrustum, RightPose, RightFrustum))
                {
                    using (var e0 = reuse.BeginEye(0, camera))
                    {
                        ExecuteFullEye0ShadowPass(camera, light);
                        e0.CompleteEye();
                    }
                    using (var e1 = reuse.BeginEye(1, camera))
                    {
                        Camera.onPreRender?.Invoke(camera);
                        light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                        light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                        e1.CompleteEye();
                    }
                }
            };

            // Warm up 5 stereo pairs (one-time CommandBuffer, RenderTexture, and light discovery caches).
            for (int w = 1; w <= 5; ++w)
                runPair(w);

            long beforeReuses = reuse.Eye1ReusesCompleted;

            // Measure 1,000 stereo pairs for strictly 0 B managed allocations.
            NoAllocations.OnCurrentThread(check, 1000, runPair, start: 1000);

            check(reuse.Eye1ReusesCompleted - beforeReuses == 1000,
                "All 1,000 steady-state stereo pairs completed Eye 1 shadow reuse");
        }
    }

    static void CheckOpenXrAdapterLifecycleAndZeroAlloc(Action<bool, string> check)
    {
        ConfigureValidBuiltInQuality();
        Shader.ResetGlobalsForTest();
        Time.frameCount = 900;

        // OpenXRPredictedCamera uses a dedicated disabled eye camera (enabled == false).
        var predictedEye = CreatePerspectiveCamera();
        predictedEye.enabled = false;
        var separateRightEye = CreatePerspectiveCamera();
        separateRightEye.enabled = false;
        var light = CreatePrimaryDirectionalLight();
        var originalLayerDistances = new float[32];
        originalLayerDistances[4] = 55f;
        light.layerShadowCullDistances = originalLayerDistances;
        var lights = new[] { light };
        RenderSettings.sun = light;

        var matrices = CreateValidShadowMatrices();
        var spheres = CreateEnclosingCascadeSpheres();
        PublishValidEye0ShadowGlobals(matrices, spheres);

        using (var backend = CreateVerifiedBackend())
        using (var reuse = new BuiltInShadowReuse(
            new BuiltInShadowReuseConfig(true),
            backend: backend,
            findLights: () => lights))
        {
            // 1. Full Eye 0 capture -> Eye 1 reuse via OpenXR token helpers on a disabled predicted camera.
            long pairToken;
            check(reuse.BeginOpenXrPair(predictedEye, LeftPose, LeftFrustum, RightPose, RightFrustum, true, out pairToken) &&
                pairToken != 0L, "OpenXR BeginOpenXrPair accepts disabled predicted camera");
            try
            {
                long eye0Token;
                bool eye0IsReuse;
                check(reuse.BeginOpenXrEye(0, predictedEye, out eye0Token, out eye0IsReuse) &&
                    eye0Token != 0L && !eye0IsReuse && !predictedEye.AutomaticCulling,
                    "OpenXR Eye 0 arms capture and widens predicted camera cullingMatrix");
                try
                {
                    ExecuteFullEye0ShadowPass(predictedEye, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    check(reuse.CompleteOpenXrEye(eye0Token), "OpenXR Eye 0 capture verified");
                }
                finally
                {
                    reuse.EndOpenXrEye(eye0Token);
                }
                check(predictedEye.AutomaticCulling && light.TotalAttachedBuffers == 0,
                    "OpenXR Eye 0 end restores automatic cullingMatrix and detaches light buffers");

                long eye1Token;
                bool eye1IsReuse;
                check(reuse.BeginOpenXrEye(1, predictedEye, out eye1Token, out eye1IsReuse) &&
                    eye1Token != 0L && eye1IsReuse && light.shadowCustomResolution == 64 &&
                    light.layerShadowCullDistances[0] == UnityBuiltInShadowBackend.SuppressedLayerShadowDistance,
                    "OpenXR Eye 1 arms generation-only shadow reuse");
                try
                {
                    Camera.onPreRender?.Invoke(predictedEye);
                    light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                    light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                    check(reuse.CompleteOpenXrEye(eye1Token), "OpenXR Eye 1 reuse verified");
                }
                finally
                {
                    reuse.EndOpenXrEye(eye1Token);
                }
            }
            finally
            {
                reuse.EndOpenXrPair(pairToken);
            }
            check(reuse.Eye0CapturesVerified == 1 && reuse.Eye1ReusesCompleted == 1 &&
                !reuse.IsPairActive && !reuse.IsEyeScopeActive && light.TotalAttachedBuffers == 0 &&
                light.shadowCustomResolution == 2048 && light.layerShadowCullDistances[4] == 55f &&
                light.layerShadowCullDistances[0] == 0f,
                "OpenXR Eye 0 -> Eye 1 cycle restores all light/camera state");

            // 2. Eye 0 exception fails closed and restores cullingMatrix + light buffers cleanly.
            Time.frameCount = 901;
            check(reuse.BeginOpenXrPair(predictedEye, LeftPose, LeftFrustum, RightPose, RightFrustum, true, out pairToken),
                "OpenXR pair started for Eye 0 exception check");
            bool threw = false;
            try
            {
                long eye0Token;
                bool unusedReuse;
                check(reuse.BeginOpenXrEye(0, predictedEye, out eye0Token, out unusedReuse), "Eye 0 armed before throw");
                try { throw new InvalidOperationException("Simulated OpenXR Eye 0 fault"); }
                finally { reuse.EndOpenXrEye(eye0Token); }
            }
            catch (InvalidOperationException) { threw = true; }
            finally { reuse.EndOpenXrPair(pairToken); }
            check(threw && predictedEye.AutomaticCulling && light.TotalAttachedBuffers == 0 &&
                !reuse.IsPairActive && !reuse.IsEyeScopeActive && reuse.LastFallbackReason == "eye0_aborted",
                "OpenXR Eye 0 exception restores cullingMatrix and leaks no leases");

            // 3. Camera change between Eye 0 and Eye 1 (e.g. separate right camera) fails closed.
            Time.frameCount = 902;
            check(reuse.BeginOpenXrPair(predictedEye, LeftPose, LeftFrustum, RightPose, RightFrustum, true, out pairToken),
                "OpenXR pair started for camera-change check");
            try
            {
                long eye0Token;
                bool unusedReuse;
                check(reuse.BeginOpenXrEye(0, predictedEye, out eye0Token, out unusedReuse), "Eye 0 armed before camera swap");
                try
                {
                    ExecuteFullEye0ShadowPass(predictedEye, light);
                    PublishValidEye0ShadowGlobals(matrices, spheres);
                    check(reuse.CompleteOpenXrEye(eye0Token), "Eye 0 verified before camera swap");
                }
                finally { reuse.EndOpenXrEye(eye0Token); }

                long eye1Token;
                bool eye1IsReuse;
                check(!reuse.BeginOpenXrEye(1, separateRightEye, out eye1Token, out eye1IsReuse) &&
                    eye1Token == 0L && !eye1IsReuse && reuse.LastFallbackReason == "camera_changed" &&
                    light.TotalAttachedBuffers == 0 && light.shadows == LightShadows.Soft,
                    "OpenXR camera change on Eye 1 fails closed cleanly");
            }
            finally { reuse.EndOpenXrPair(pairToken); }

            // 4. SRP pipeline fails closed via OpenXR adapter helpers.
            Time.frameCount = 903;
            GraphicsSettings.currentRenderPipeline = new object();
            check(reuse.BeginOpenXrPair(predictedEye, LeftPose, LeftFrustum, RightPose, RightFrustum, true, out pairToken),
                "OpenXR pair returns cleanup token on SRP fallback");
            try
            {
                long eye0Token;
                bool unusedReuse;
                check(!reuse.BeginOpenXrEye(0, predictedEye, out eye0Token, out unusedReuse) &&
                    eye0Token == 0L && reuse.LastFallbackReason == "srp_pipeline" &&
                    light.TotalAttachedBuffers == 0,
                    "OpenXR SRP pipeline refuses shadow reuse cleanly");
            }
            finally { reuse.EndOpenXrPair(pairToken); }
            GraphicsSettings.currentRenderPipeline = null;

            // 5. 1,000 steady-state stereo pairs via OpenXR adapter helpers allocate strictly 0 B.
            Action<int> runOpenXrPair = frame =>
            {
                Time.frameCount = frame;
                long pt;
                if (!reuse.BeginOpenXrPair(predictedEye, LeftPose, LeftFrustum, RightPose, RightFrustum, true, out pt))
                    return;
                try
                {
                    long e0;
                    bool e0Reuse;
                    if (reuse.BeginOpenXrEye(0, predictedEye, out e0, out e0Reuse))
                    {
                        try
                        {
                            ExecuteFullEye0ShadowPass(predictedEye, light);
                            reuse.CompleteOpenXrEye(e0);
                        }
                        finally { reuse.EndOpenXrEye(e0); }
                    }
                    long e1;
                    bool e1Reuse;
                    if (reuse.BeginOpenXrEye(1, predictedEye, out e1, out e1Reuse))
                    {
                        try
                        {
                            Camera.onPreRender?.Invoke(predictedEye);
                            light.ExecuteCommandBufferEvent(LightEvent.BeforeScreenspaceMask);
                            light.ExecuteCommandBufferEvent(LightEvent.AfterScreenspaceMask);
                            reuse.CompleteOpenXrEye(e1);
                        }
                        finally { reuse.EndOpenXrEye(e1); }
                    }
                }
                finally { reuse.EndOpenXrPair(pt); }
            };

            for (int w = 910; w < 915; ++w)
                runOpenXrPair(w);

            long reusesBefore = reuse.Eye1ReusesCompleted;
            NoAllocations.OnCurrentThread(check, 1000, runOpenXrPair, start: 2000);
            check(reuse.Eye1ReusesCompleted - reusesBefore == 1000 &&
                !reuse.IsPairActive && !reuse.IsEyeScopeActive &&
                light.TotalAttachedBuffers == 0 && light.shadowCustomResolution == 2048 &&
                light.layerShadowCullDistances[4] == 55f && predictedEye.AutomaticCulling,
                "All 1,000 OpenXR Built-in shadow reuse pairs allocated 0 B and restored state");
        }
    }
}
