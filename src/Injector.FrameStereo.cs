using System;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)] static extern void SetEyeTextureTopDown(int topDown);
    HdrpSinglePassStereo hdrpSinglePass;
    HdrpSharedStereoCull hdrpSharedCull;
    HdrpVrFrameProfile hdrpVrProfile;
    internal bool suppressingHudCapture;
    bool eyeTextureTopDownState;
    int frameHudInterval = 1;
    bool hdrpSinglePassRequested;
    bool hdrpSharedCullRequested;
    bool hdrpMultiPassFallbackAllowed;
    bool hdrpUseOcclusionMesh = true;
    HdrpVrPerformanceMode hdrpVrPerformanceMode = HdrpVrPerformanceMode.Off;
    float hdrpVrLodBias;

    bool IsFrameStandaloneSession()
    {
        return session != null && session.Available && IsFrameStandaloneArm64Env();
    }

    void BindFrameRenderingSettings()
    {
        bool frameStandalone = IsFrameStandaloneSession();
        bool frameHdrp = frameStandalone && FrameHud.IsSupported();
        bool frameBuiltIn = frameStandalone && ViewmodelPass.BuiltIn;

        frameHudInterval = HdrpStereoCapability.ClampHudInterval(Config.Bind("UI", "FrameCompositorHudInterval", (frameHdrp || frameBuiltIn) ? 6 : 1,
            "Steam Frame HUD redraw interval in frames (1 to 12). Higher values reduce overlay CPU/GPU cost while keeping 72 Hz head-tracked reprojection. Restart required.").Value);

        hdrpSinglePassRequested = Config.Bind("Rendering", "HdrpSinglePassStereo", frameHdrp,
            "Unity 2022.3+ / Unity 6 HDRP Single-Pass Instanced stereo via XRPass Texture2DArray. Enabled opportunistically on Steam Frame standalone only when STEREO_INSTANCING_ON shader variants are verified; otherwise falls back to Multi-Pass XRLayout. Restart required.").Value;

        hdrpSharedCullRequested = Config.Bind("Rendering", "HdrpSharedStereoCull", frameHdrp,
            "Unity 2022.3+ / Unity 6 HDRP Multi-Pass XRLayout with shared stereo culling (works with standard flat-screen shaders). Default fallback on Steam Frame standalone for supported HDRP builds. Restart required.").Value;

        hdrpVrPerformanceMode = Config.Bind("Rendering", "HdrpVrPerformanceMode",
            frameHdrp ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off,
            "Reversible Unity 2022.3+ / Unity 6 HDRP VR FrameSettings profile applied only during stereo eye rendering. Off, Balanced, Performance, PerformanceLite, UltraFast, Forward, or ForwardFast. Restart required.").Value;

        builtInVrPerformanceMode = Config.Bind("Rendering", "BuiltInVrPerformanceMode",
            frameBuiltIn ? BuiltInVrPerformanceMode.PerformanceLite : BuiltInVrPerformanceMode.Off,
            "Reversible Built-in RP VR performance profile for Steam Frame standalone (shadow caps, Post-Processing Stack v2 and heavy camera effect neutralization during eye rendering). Off, Balanced, Performance, PerformanceLite, or UltraFast. Restart required.").Value;

        hdrpVrLodBias = Config.Bind("Rendering", "HdrpVrLodBias", 0f,
            "Optional Unity 6 HDRP FrameSettings LOD bias override during VR eye rendering (0 uses mode default, 0.2 to 2.0 overrides). Restart required.").Value;
        if (hdrpVrLodBias < 0f || float.IsNaN(hdrpVrLodBias) || float.IsInfinity(hdrpVrLodBias)) hdrpVrLodBias = 0f;
        else if (hdrpVrLodBias > 0f && hdrpVrLodBias < 0.2f) hdrpVrLodBias = 0.2f;
        else if (hdrpVrLodBias > 2f) hdrpVrLodBias = 2f;
    }

    void InitializeFrameStereoRoutes()
    {
        DisposeFrameStereoRoutes();
        if (hdrpVrPerformanceMode != HdrpVrPerformanceMode.Off)
        {
            hdrpVrProfile = new HdrpVrFrameProfile(hdrpVrPerformanceMode, hdrpVrLodBias, m => Logger.LogInfo(m));
            if (!hdrpVrProfile.Valid) hdrpVrProfile = null;
        }
        if (builtInVrPerformanceMode != BuiltInVrPerformanceMode.Off && ViewmodelPass.BuiltIn)
        {
            builtInVrProfile = new BuiltInVrFrameProfile(builtInVrPerformanceMode, m => Logger.LogInfo(m));
            if (!builtInVrProfile.Valid) builtInVrProfile = null;
        }
        if (!hdrpSinglePassRequested && !hdrpSharedCullRequested)
            return;

        hdrpUseOcclusionMesh = Config.Bind("Rendering", "HiddenAreaMesh", true,
            "Pre-fill depth in lens-hidden regions when the headset supplies an occlusion mesh. Restart required.").Value;

        var probe = HdrpSinglePassStereo.ProbeCapability(hdrpSinglePassRequested, hdrpSharedCullRequested);
        var decision = HdrpStereoCapability.Evaluate(probe);
        hdrpMultiPassFallbackAllowed = decision.MultiPassAdmitted;
        Logger.LogInfo("HDRP_STEREO_CAPABILITY route=" + decision.Route + " fallback=" + decision.FallbackRoute +
            " reason=" + decision.Reason + " xrMaxViews=" + probe.XrMaxViews +
            " globalStereoKw=" + probe.HasGlobalStereoInstancingKeyword +
            " defaultShaderStereo=" + (probe.HasDefaultShader ? probe.DefaultShaderSupportsStereoInstancing.ToString() : "none") +
            " sceneStereoShaders=" + probe.StereoInstancingSceneShaders + "/" + probe.InspectedSceneShaders);

        if (decision.Route == HdrpStereoRoute.SinglePassInstanced)
            hdrpSinglePass = HdrpSinglePassStereo.TryCreate(hdrpUseOcclusionMesh, decision, m => Logger.LogInfo(m));

        // Install Multi-Pass XRLayout only when SPI is inactive (avoid double Harmony hooks).
        if (hdrpSinglePass == null && decision.MultiPassAdmitted)
            hdrpSharedCull = HdrpSharedStereoCull.TryCreate(hdrpUseOcclusionMesh, m => Logger.LogInfo(m));
    }

    void PromoteMultiPassFallbackAfterSpiFault()
    {
        if (hdrpSinglePass != null)
        {
            try { hdrpSinglePass.Dispose(); }
            catch (Exception error) { Logger.LogError(error); }
            hdrpSinglePass = null;
        }
        if (hdrpSharedCull == null && hdrpMultiPassFallbackAllowed)
        {
            hdrpMultiPassFallbackAllowed = false;
            hdrpSharedCull = HdrpSharedStereoCull.TryCreate(hdrpUseOcclusionMesh, m => Logger.LogInfo(m));
            Logger.LogInfo("HDRP_SPI_FALLBACK_ROUTE multipassReady=" + (hdrpSharedCull != null && hdrpSharedCull.Ready));
        }
    }

    void DisposeFrameStereoRoutes()
    {
        hdrpMultiPassFallbackAllowed = false;
        if (hdrpSinglePass != null)
        {
            try { hdrpSinglePass.Dispose(); }
            catch (Exception error) { Logger.LogError(error); }
            hdrpSinglePass = null;
        }
        if (hdrpSharedCull != null)
        {
            try { hdrpSharedCull.Dispose(); }
            catch (Exception error) { Logger.LogError(error); }
            hdrpSharedCull = null;
        }
        if (hdrpVrProfile != null)
        {
            hdrpVrProfile.RestoreSessionQuality();
            hdrpVrProfile = null;
        }
        if (builtInVrProfile != null)
        {
            builtInVrProfile.Dispose();
            builtInVrProfile = null;
        }
    }

        bool TryRenderHdrpSharedCull(
        Camera camera,
        StereoOptics optics,
        RigidPose[] actualEyes,
        Matrix4x4[] beforeRenderProjection,
        ref EyeNearClipScope eyeClip,
        EyeFarClipLimit.Pair farClip,
        CameraFieldOfViewScope eyeFov,
        bool measurePair,
        Action recordOwnedPose)
    {
        if (hdrpSharedCull == null || !hdrpSharedCull.Ready) return false;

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
            return hdrpSharedCull.RenderStereoPair(
                camera, eyes[0], eyes[1],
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

        bool TryRenderHdrpSinglePass(
        Camera camera,
        StereoOptics optics,
        RigidPose[] actualEyes,
        Matrix4x4[] beforeRenderProjection,
        ref EyeNearClipScope eyeClip,
        EyeFarClipLimit.Pair farClip,
        CameraFieldOfViewScope eyeFov,
        bool measurePair,
        Action recordOwnedPose)
    {
        if (hdrpSinglePass == null || !hdrpSinglePass.Ready) return false;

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
            bool ok = hdrpSinglePass.RenderStereoPair(
                camera, eyes[0], eyes[1],
                actualEyes[0], leftPos, leftRot, leftProj,
                actualEyes[1], rightPos, rightRot, rightProj,
                hdrpVrProfile != null && hdrpVrProfile.DisablesShadows,
                hdrpVrProfile != null && hdrpVrProfile.DisablesProbes,
                timingEvent, measurePair, recordOwnedPose);
            if (!ok && hdrpSinglePass != null && !hdrpSinglePass.Ready)
                PromoteMultiPassFallbackAfterSpiFault();
            return ok;
        }
        finally
        {
            suppressingHudCapture = false;
            if (camera != null && camera.fieldOfView != savedFov)
                camera.fieldOfView = savedFov;
        }
    }
}
