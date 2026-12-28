using System;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)] static extern void SetEyeTextureTopDown(int topDown);
    [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)] static extern void SetEyeTextureBounds(float uScale, float vScale);
    HdrpXrLayout hdrpRenderer;
    HdrpVrFrameProfile hdrpVrProfile;
    internal bool suppressingHudCapture;
    bool eyeTextureTopDownState, hdrpMultiPassFallbackAllowed;
    float eyeTextureBoundsU = 1f, eyeTextureBoundsV = 1f;
    bool eyeTextureBoundsUnavailable;

    bool ApplyOpenVrEyeTextureBounds(float uScale, float vScale)
    {
        if (eyeTextureBoundsUnavailable) return false;
        if (uScale == eyeTextureBoundsU && vScale == eyeTextureBoundsV) return true;
        try
        {
            SetEyeTextureBounds(uScale, vScale);
            eyeTextureBoundsU = uScale;
            eyeTextureBoundsV = vScale;
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            eyeTextureBoundsUnavailable = true;
            return false;
        }
        catch (DllNotFoundException)
        {
            eyeTextureBoundsUnavailable = true;
            return false;
        }
    }

    partial void ResetOpenVrEyeTextureBounds()
    {
        ApplyOpenVrEyeTextureBounds(1f, 1f);
    }

    void BindFrameRenderingSettings()
    {
        bool standalone = resolved.FrameArm64 && session.Available;
        bool frameHdrp = standalone && FrameHud.IsSupported();
        bool frameBuiltIn = standalone && ViewmodelPass.BuiltIn;
        bool hud = standalone && Config.Bind("UI", "FrameCompositorHud", frameHdrp,
            "Unity 2022.3+ / Unity 6 HDRP on Steam Frame. Draw the screen UI once at desktop resolution in a head-relative OpenVR overlay. Restart required.").Value;
        int interval = Config.Bind("UI", "FrameCompositorHudInterval", (frameHdrp || frameBuiltIn) ? 6 : 1,
            "Steam Frame HUD redraw interval in frames (1 to 12). Higher values reduce overlay CPU/GPU cost while keeping 72 Hz head-tracked reprojection. Restart required.").Value;

        bool singlePass = Config.Bind("Rendering", "HdrpSinglePassStereo", frameHdrp,
            "Unity 2022.3+ / Unity 6 HDRP Single-Pass Instanced stereo via XRPass Texture2DArray. Enabled opportunistically on Steam Frame standalone only when STEREO_INSTANCING_ON shader variants are verified; otherwise falls back to Multi-Pass XRLayout. Restart required.").Value;

        bool sharedCull = Config.Bind("Rendering", "HdrpSharedStereoCull", frameHdrp,
            "Unity 2022.3+ / Unity 6 HDRP Multi-Pass XRLayout with shared stereo culling (works with standard flat-screen shaders). Default fallback on Steam Frame standalone for supported HDRP builds. Restart required.").Value;

        HdrpVrPerformanceMode defaultHdrpMode = frameHdrp ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off;
        string configuredHdrpModeRaw = Config.Bind("Rendering", "HdrpVrPerformanceMode",
            UnifiedPerformancePreset.AutoSettingToken,
            "Reversible Unity 2022.3+ / Unity 6 HDRP VR FrameSettings profile applied only during stereo eye rendering. Auto (inherit from PerformancePreset), Off, Balanced, Performance, PerformanceLite, UltraFast, Forward, or ForwardFast. Restart required.").Value;
        var mode = ResolveHdrpVrPerformanceMode(standalone, frameHdrp, configuredHdrpModeRaw, defaultHdrpMode);

        builtInVrPerformanceMode = Config.Bind("Rendering", "BuiltInVrPerformanceMode",
            frameBuiltIn ? BuiltInVrPerformanceMode.PerformanceLite : BuiltInVrPerformanceMode.Off,
            "Reversible Built-in RP VR performance profile for Steam Frame standalone (shadow caps, Post-Processing Stack v1/v2 and heavy camera effect neutralization during eye rendering). Off, Balanced, Performance, PerformanceLite, or UltraFast. Restart required.").Value;

        float lodBias = Config.Bind("Rendering", "HdrpVrLodBias", 0f,
            "Optional Unity 6 HDRP FrameSettings LOD bias override during VR eye rendering (0 uses mode default, 0.2 to 2.0 overrides). Restart required.").Value;
        resolved.BindFrame(new ResolvedSession.FrameSettings(hud, interval, singlePass, sharedCull, mode, lodBias));
    }

    partial void InitializeFrameStereoRoutes()
    {
        DisposeFrameStereoRoutes();
        var settings = resolved.Frame;
        var pipeline = resolved.Pipeline;
        bool hdrp = pipeline.Supported && pipeline.Kind == RenderPipelineKind.HighDefinition;
        bool profile = settings.Mode != HdrpVrPerformanceMode.Off;
        if (hdrp && profile)
        {
            hdrpVrProfile = new HdrpVrFrameProfile(pipeline.Asset, settings.Mode, settings.LodBias, m => Logger.LogInfo(m));
            if (!hdrpVrProfile.Valid) hdrpVrProfile = null;
        }
        resolved.Record(SessionFeature.HdrpProfile, profile, hdrpVrProfile != null, "profile_unavailable");
        if (builtInVrPerformanceMode != BuiltInVrPerformanceMode.Off && ViewmodelPass.BuiltIn)
        {
            builtInVrProfile = new BuiltInVrFrameProfile(builtInVrPerformanceMode, m => Logger.LogInfo(m));
            if (!builtInVrProfile.Valid) builtInVrProfile = null;
        }
        if (!settings.SinglePass && !settings.SharedCull) return;

        var probe = HdrpXrLayout.ProbeCapability(hdrp ? pipeline.Asset : null, settings.SinglePass, settings.SharedCull);
        var decision = HdrpStereoCapability.Evaluate(probe);
        Logger.LogInfo("HDRP_STEREO_CAPABILITY route=" + decision.Route + " fallback=" + decision.FallbackRoute +
            " reason=" + decision.Reason + " xrMaxViews=" + probe.XrMaxViews +
            " globalStereoKw=" + probe.HasGlobalStereoInstancingKeyword +
            " defaultShaderStereo=" + (probe.HasDefaultShader ? probe.DefaultShaderSupportsStereoInstancing.ToString() : "none") +
            " sceneStereoShaders=" + probe.StereoInstancingSceneShaders + "/" + probe.InspectedSceneShaders);

        bool spi = decision.Route == HdrpStereoRoute.SinglePassInstanced;
        if (spi)
            hdrpRenderer = HdrpXrLayout.TryCreate(pipeline.Asset, true, resolved.HiddenArea, m => Logger.LogInfo(m));
        resolved.Record(SessionFeature.HdrpSinglePass, settings.SinglePass, hdrpRenderer != null,
            spi ? "hook_unavailable" : "capability_refused");
        hdrpMultiPassFallbackAllowed = decision.MultiPassAdmitted;
        if (hdrpRenderer == null && hdrpMultiPassFallbackAllowed) InstallMultiPass();
        else resolved.Record(SessionFeature.HdrpMultiPass, settings.SharedCull, false,
            hdrpMultiPassFallbackAllowed ? "single_pass_active" : "capability_refused");
    }

    // The two Harmony patches must never be installed together.
    void InstallMultiPass()
    {
        hdrpMultiPassFallbackAllowed = false;
        hdrpRenderer = HdrpXrLayout.TryCreate(resolved.Pipeline.Asset, false, resolved.HiddenArea, m => Logger.LogInfo(m));
        resolved.Record(SessionFeature.HdrpMultiPass, true, hdrpRenderer != null, "hook_unavailable");
    }

    void ReleaseHdrpRenderer()
    {
        var renderer = hdrpRenderer;
        hdrpRenderer = null;
        try { renderer?.Dispose(); }
        catch (Exception error) { Logger.LogError(error); }
    }

    partial void DisposeFrameStereoRoutes()
    {
        hdrpMultiPassFallbackAllowed = false;
        ReleaseHdrpRenderer();
        var profile = hdrpVrProfile;
        hdrpVrProfile = null;
        try { profile?.RestoreSessionQuality(); }
        catch (Exception error) { Logger.LogError(error); }
        var builtIn = builtInVrProfile;
        builtInVrProfile = null;
        try { builtIn?.Dispose(); }
        catch (Exception error) { Logger.LogError(error); }
    }

    void SetEyeOrientation(bool topDown)
    {
        if (eyeTextureTopDownState == topDown) return;
        SetEyeTextureTopDown(topDown ? 1 : 0);
        eyeTextureTopDownState = topDown;
    }

    bool RenderHdrp(HdrpXrLayout renderer, Camera camera, StereoOptics optics,
        RenderTexture left, RenderTexture right, ref EyeNearClipScope eyeClip,
        EyeFarClipLimit.Pair farClip, bool measurePair, Action recordOwnedPose)
    {
        var actualEyes = pairActualEyes;
        var beforeRenderProjection = pairBeforeRenderProjection;
        eyeClip.Apply();
        var leftPos = Vector(actualEyes[0].Position);
        var leftRot = QuaternionValue(actualEyes[0].Rotation);
        var rightPos = Vector(actualEyes[1].Position);
        var rightRot = QuaternionValue(actualEyes[1].Rotation);

        Matrix4x4 leftProj, rightProj;
        if (eyeFarClip != null)
        {
            farClip.Project(optics[0]);
            leftProj = camera.projectionMatrix;
            farClip.Project(optics[1]);
            rightProj = camera.projectionMatrix;
        }
        else
        {
            leftProj = EyeCameraProjection.Projection(optics[0], camera.nearClipPlane, camera.farClipPlane, null);
            rightProj = EyeCameraProjection.Projection(optics[1], camera.nearClipPlane, camera.farClipPlane, null);
        }
        beforeRenderProjection[0] = leftProj;
        beforeRenderProjection[1] = rightProj;

        float savedFov = camera.fieldOfView;
        suppressingHudCapture = true;
        try
        {
            return renderer.RenderStereoPair(
                camera, left, right,
                actualEyes[0], leftPos, leftRot, leftProj,
                actualEyes[1], rightPos, rightRot, rightProj,
                hdrpVrProfile != null && hdrpVrProfile.DisablesShadows,
                hdrpVrProfile != null && hdrpVrProfile.DisablesProbes,
                timingEvent, measurePair, recordOwnedPose);
        }
        finally
        {
            suppressingHudCapture = false;
            if (camera != null && camera.fieldOfView != savedFov)
                camera.fieldOfView = savedFov;
        }
    }
}
