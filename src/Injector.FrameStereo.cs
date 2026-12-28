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
    HdrpVrPerformanceMode hdrpVrPerformanceMode = HdrpVrPerformanceMode.Off;
    float hdrpVrLodBias;

    bool IsFrameStandaloneSession()
    {
        return session != null && session.Available &&
            Environment.GetEnvironmentVariable("UGEVR_FRAME_STANDALONE") == "1";
    }

    void BindFrameRenderingSettings()
    {
        bool frameStandalone = IsFrameStandaloneSession();
        bool frameHdrp = frameStandalone && FrameHud.IsSupported();

        frameHudInterval = Config.Bind("UI", "FrameCompositorHudInterval", frameHdrp ? 6 : 1,
            "Unity 6 HDRP Steam Frame HUD redraw interval in frames (1 to 12). Higher values reduce overlay CPU cost while keeping 72 Hz head-tracked reprojection. Restart required.").Value;
        if (frameHudInterval < 1) frameHudInterval = 1;
        else if (frameHudInterval > 12) frameHudInterval = 12;

        hdrpSinglePassRequested = Config.Bind("Rendering", "HdrpSinglePassStereo", frameHdrp,
            "Unity 6 HDRP Single-Pass Instanced stereo via XRPass Texture2DArray. Enabled by default on Steam Frame standalone for Unity 6 HDRP. Restart required.").Value;

        hdrpSharedCullRequested = Config.Bind("Rendering", "HdrpSharedStereoCull", false,
            "Unity 6 HDRP Two-Eye shared stereo culling. Runs HDRenderPipeline.TryCull once with a stereo union frustum and reuses results for the right eye while preserving fast Texture2D per-eye rendering. Restart required.").Value;

        hdrpVrPerformanceMode = Config.Bind("Rendering", "HdrpVrPerformanceMode",
            frameHdrp ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off,
            "Reversible Unity 6 HDRP VR FrameSettings profile applied only during stereo eye rendering. Off, Balanced, Performance, PerformanceLite, UltraFast, Forward, or ForwardFast. Restart required.").Value;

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
        if (hdrpSharedCullRequested)
        {
            bool useOcclusion = Config.Bind("Rendering", "HiddenAreaMesh", true,
                "Pre-fill depth in lens-hidden regions when the headset supplies an occlusion mesh. Restart required.").Value;
            hdrpSharedCull = HdrpSharedStereoCull.TryCreate(useOcclusion, m => Logger.LogInfo(m));
        }
        if (hdrpSinglePassRequested)
        {
            bool useOcclusion = Config.Bind("Rendering", "HiddenAreaMesh", true,
                "Pre-fill depth in lens-hidden regions when the headset supplies an occlusion mesh. Restart required.").Value;
            hdrpSinglePass = HdrpSinglePassStereo.TryCreate(useOcclusion, m => Logger.LogInfo(m));
        }
    }

    void DisposeFrameStereoRoutes()
    {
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
    }

    bool TryRenderHdrpSharedCull(
        Camera camera,
        StereoOptics optics,
        RigidPose[] actualEyes,
        Matrix4x4[] beforeRenderProjection,
        EyeNearClipScope eyeClip,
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
                leftPos, leftRot, leftProj,
                rightPos, rightRot, rightProj,
                disableOcclusionCulling, timingEvent, measurePair, recordOwnedPose);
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
        EyeNearClipScope eyeClip,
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
            return hdrpSinglePass.RenderStereoPair(
                camera, eyes[0], eyes[1],
                leftPos, leftRot, leftProj,
                rightPos, rightRot, rightProj,
                disableOcclusionCulling,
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
