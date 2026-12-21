using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpHdrpFrameSettingsChecks
{
    enum MockFrameSettingsField
    {
        LitShaderMode = 0, // Safe: must remain untouched
        MotionBlur = 1,
        Vignette = 2,
        ChromaticAberration = 3,
        DepthOfField = 4,
        LensDistortion = 5,
        SSR = 6,
        SSAO = 7,
        Bloom = 8
    }

    // Value-type struct mirroring HDRP's UnityEngine.Rendering.HighDefinition.FrameSettings
    struct MockFrameSettings
    {
        public uint Bits;
        public MockFrameSettingsField ThrowOnDisableField;

        public bool IsEnabled(MockFrameSettingsField field)
        {
            return (Bits & (1u << (int)field)) != 0;
        }

        public void SetEnabled(MockFrameSettingsField field, bool value)
        {
            uint mask = 1u << (int)field;
            if (value) Bits |= mask;
            else Bits &= ~mask;

            if (!value && field == ThrowOnDisableField && ThrowOnDisableField != MockFrameSettingsField.LitShaderMode)
                throw new InvalidOperationException("Simulated HDRP FrameSettings SetEnabled fault on " + field);
        }
    }

    sealed class MockHDAdditionalCameraData
    {
        public bool customRenderingSettings;
        public MockFrameSettings renderingPathCustomFrameSettings;
    }

    sealed class MockHDRenderPipelineAsset { }

    static class MockHdrpManager
    {
        public struct Context { }
        public static event Action<Context, Camera> beginCameraRendering;
        public static event Action<Context, Camera> endCameraRendering;
        public static void FireBegin(Camera c) => beginCameraRendering?.Invoke(default(Context), c);
        public static void FireEnd(Camera c) => endCameraRendering?.Invoke(default(Context), c);
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            var assetA = new MockHDRenderPipelineAsset();
            var assetB = new MockHDRenderPipelineAsset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = assetA;

            var hdData = new MockHDAdditionalCameraData
            {
                customRenderingSettings = true,
                renderingPathCustomFrameSettings = new MockFrameSettings
                {
                    Bits = (1u << (int)MockFrameSettingsField.LitShaderMode) |
                           (1u << (int)MockFrameSettingsField.MotionBlur) |
                           (1u << (int)MockFrameSettingsField.Vignette) |
                           (1u << (int)MockFrameSettingsField.ChromaticAberration) |
                           (1u << (int)MockFrameSettingsField.DepthOfField) |
                           (1u << (int)MockFrameSettingsField.LensDistortion) |
                           (1u << (int)MockFrameSettingsField.SSR) |
                           (1u << (int)MockFrameSettingsField.SSAO) |
                           (1u << (int)MockFrameSettingsField.Bloom)
                }
            };

            var cam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var scanner = new SrpHdrpFrameSettingsScanner(typeof(MockHDAdditionalCameraData), _ => hdData);
            check(scanner.IsBindingValid && scanner.BoundHazardFieldCount == 8,
                "SrpHdrpFrameSettingsScanner bound all 8 VR-hazardous FrameSettingsField bits (skipping LitShaderMode)");

            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                RenderPipelineManagerType = typeof(MockHdrpManager),
                CameraType = typeof(Camera)
            };

            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
            var cfg = new SrpCoordinatorConfig(true, true, false, false);
            var logs = new List<string>();

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, msg => logs.Add(msg), 10000, scanner))
            {
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(host.LastHdrpFrameSettingsScan.Succeeded &&
                          host.LastHdrpFrameSettingsScan.CamerasInspected == 1 &&
                          host.LastHdrpFrameSettingsScan.TargetsRegistered == 8,
                        "Scanned HDAdditionalCameraData and registered 8 FrameSettings targets");

                    using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false))
                    {
                        check(l.Active && host.HasActiveHdrpFrameSettingsNeutralization,
                            "HasActiveHdrpFrameSettingsNeutralization is true inside active eye scope");
                        check(hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.LitShaderMode),
                            "Safe LitShaderMode bit untouched");
                        check(!hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.Vignette) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.ChromaticAberration) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.DepthOfField) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.LensDistortion) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSAO) &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.Bloom),
                            "All 8 VR-hazardous HDRP FrameSettings bits suppressed during Left eye");
                        l.CommitLeftEyeIfAuthorized();
                    }

                    check(!host.HasActiveHdrpFrameSettingsNeutralization,
                        "HasActiveHdrpFrameSettingsNeutralization reverts to false after EyeScope.Dispose()");
                    check(hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur) &&
                          hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.Vignette) &&
                          hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR) &&
                          hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSAO),
                        "All HDRP FrameSettings bits restored after Left eye");

                    using (var r = host.BeginEye(1, cam, 1, 80f, 4, 0UL, true, false))
                    {
                        check(host.HasActiveHdrpFrameSettingsNeutralization &&
                              !hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                            "HDRP FrameSettings bits suppressed on Right eye");
                    }
                    check(hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "HDRP FrameSettings bits restored after Right eye");
                }

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag) &&
                      diag.PipelineKind == RenderPipelineKind.HighDefinition &&
                      diag.HdrpFrameSettingsTargetsRegistered == 8,
                    "Diagnostics reports HdrpFrameSettingsTargetsRegistered=8");
                check(logs.Count == 1 && logs[0].Contains("hdrpFrameTargets=8"),
                    "SRP_COORDINATOR_STATS includes hdrpFrameTargets=8");

                // 2. Zero-allocation hot path across 1,000 HDRP FrameSettings stereo pairs (proves no struct boxing!)
                for (int i = 2; i < 12; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 12; i < 1012; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0UL, true, false))
                        {
                            if (hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur))
                                throw new InvalidOperationException("FrameSettings MotionBlur not suppressed");
                            l.CommitLeftEyeIfAuthorized();
                        }
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B allocated across 1,000 HDRP FrameSettings pairs, got " + (after - before));

                // 3. Pipeline asset swap with customRenderingSettings=false -> auto-rescan registers 0 targets
                hdData.customRenderingSettings = false;
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = assetB;
                using (var pair = host.BeginPair(2000, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, cam, 2000, 80f, 4, 0UL, true, false))
                {
                    check(host.LastHdrpFrameSettingsScan.TargetsRegistered == 0 && !host.HasActiveHdrpFrameSettingsNeutralization,
                        "Pipeline swap rescan with customRenderingSettings=false registers 0 FrameSettings targets");
                }
            }

            // 4. Already-disabled FrameSettings hazard bits MUST report HasActiveHdrpFrameSettingsNeutralization == false
            hdData.customRenderingSettings = true;
            hdData.renderingPathCustomFrameSettings.Bits = 1u << (int)MockFrameSettingsField.LitShaderMode;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets, null, null, null, null, null, 120, scanner))
            {
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false))
                {
                    check(!host.HasActiveHdrpFrameSettingsNeutralization,
                        "Already-disabled FrameSettings bits report HasActiveHdrpFrameSettingsNeutralization == false");
                }
                check(hdData.renderingPathCustomFrameSettings.Bits == (1u << (int)MockFrameSettingsField.LitShaderMode),
                    "Already-disabled FrameSettings bits remain disabled after dispose");
            }

            // 5. Fault rollback: throwing SetEnabled rolls back all prior FrameSettings bits cleanly
            hdData.renderingPathCustomFrameSettings.Bits =
                (1u << (int)MockFrameSettingsField.LitShaderMode) |
                (1u << (int)MockFrameSettingsField.MotionBlur) |
                (1u << (int)MockFrameSettingsField.Vignette) |
                (1u << (int)MockFrameSettingsField.SSR);
            hdData.renderingPathCustomFrameSettings.ThrowOnDisableField = MockFrameSettingsField.SSR;

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets, null, null, null, null, null, 120, scanner))
            {
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false))
                {
                    check(!l.Active && !host.HasActiveHdrpFrameSettingsNeutralization,
                        "Throwing FrameSettings bit fails closed");
                }
                SrpCoordinatorDiagnostics faultDiag;
                check(host.Faulted &&
                      hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur) &&
                      hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.Vignette) &&
                      hdData.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR) &&
                      host.TryReadDiagnostics(out faultDiag) && faultDiag.RollbackCount == 1 && faultDiag.FaultCount == 1,
                    "Fault rollback restores all previously cleared HDRP FrameSettings bits cleanly");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
