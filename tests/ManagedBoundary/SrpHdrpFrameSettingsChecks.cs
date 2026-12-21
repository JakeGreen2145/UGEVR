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

            // 6. HighDefinitionCameraPass private eye camera flow:
            //    BeginPair(sourceCam) -> CopyTo(sourceHdData -> eyeHdData) -> BeginEye(eye, privateEyeCam)
            //    The actual eye render callback MUST observe suppressed FrameSettings on privateEyeCam,
            //    and BOTH sourceCam and privateEyeCam must restore cleanly on Dispose!
            var sourceCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var privateEyeLeft = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var privateEyeRight = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };

            uint fullHazardBits =
                (1u << (int)MockFrameSettingsField.LitShaderMode) |
                (1u << (int)MockFrameSettingsField.MotionBlur) |
                (1u << (int)MockFrameSettingsField.Vignette) |
                (1u << (int)MockFrameSettingsField.SSR);

            var sourceHd = new MockHDAdditionalCameraData
            {
                customRenderingSettings = true,
                renderingPathCustomFrameSettings = new MockFrameSettings { Bits = fullHazardBits }
            };
            var eyeLeftHd = new MockHDAdditionalCameraData();
            var eyeRightHd = new MockHDAdditionalCameraData();

            var multiCamScanner = new SrpHdrpFrameSettingsScanner(
                typeof(MockHDAdditionalCameraData),
                c => ReferenceEquals(c, sourceCam) ? (object)sourceHd :
                     ReferenceEquals(c, privateEyeLeft) ? (object)eyeLeftHd :
                     ReferenceEquals(c, privateEyeRight) ? (object)eyeRightHd : null);

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets, null, null, null, null, null, 120, multiCamScanner))
            {
                bool leftCallbackSawSuppressed = false;
                bool rightCallbackSawSuppressed = false;

                using (var pair = host.BeginPair(1, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    // Simulate HighDefinitionCameraPass.Render() copying source HDAdditionalCameraData -> eyes[0] BEFORE BeginEye()
                    eyeLeftHd.customRenderingSettings = sourceHd.customRenderingSettings;
                    eyeLeftHd.renderingPathCustomFrameSettings = sourceHd.renderingPathCustomFrameSettings;

                    using (var l = host.BeginEye(0, privateEyeLeft, 1, 80f, 4, 0UL, true, false))
                    {
                        leftCallbackSawSuppressed =
                            eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.LitShaderMode) &&
                            !eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur) &&
                            !eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.Vignette) &&
                            !eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR);
                        MockHdrpManager.FireBegin(privateEyeLeft);
                        l.CommitLeftEyeIfAuthorized();
                        MockHdrpManager.FireEnd(privateEyeLeft);
                    }
                    check(leftCallbackSawSuppressed,
                        "Private HDRP Left eye camera render callback saw suppressed FrameSettings after CopyTo()");
                    check(eyeLeftHd.renderingPathCustomFrameSettings.Bits == fullHazardBits &&
                          sourceHd.renderingPathCustomFrameSettings.Bits == fullHazardBits,
                        "Both private Left eye camera and source camera restored cleanly after Left EyeLease.Dispose()");

                    // Simulate CopyTo -> eyes[1] BEFORE BeginEye(1)
                    eyeRightHd.customRenderingSettings = sourceHd.customRenderingSettings;
                    eyeRightHd.renderingPathCustomFrameSettings = sourceHd.renderingPathCustomFrameSettings;

                    using (var r = host.BeginEye(1, privateEyeRight, 1, 80f, 4, 0UL, true, false))
                    {
                        rightCallbackSawSuppressed =
                            eyeRightHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.LitShaderMode) &&
                            !eyeRightHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur) &&
                            !eyeRightHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR);
                        MockHdrpManager.FireBegin(privateEyeRight);
                        MockHdrpManager.FireEnd(privateEyeRight);
                    }
                    check(rightCallbackSawSuppressed,
                        "Private HDRP Right eye camera render callback saw suppressed FrameSettings after CopyTo()");
                    check(eyeRightHd.renderingPathCustomFrameSettings.Bits == fullHazardBits &&
                          sourceHd.renderingPathCustomFrameSettings.Bits == fullHazardBits,
                        "Both private Right eye camera and source camera restored cleanly after Right EyeLease.Dispose()");
                }

                // Warmup + verify 0 B hot-path allocations across 1,000 private-eye HDRP pairs
                for (int i = 2; i < 12; ++i)
                {
                    using (var pair = host.BeginPair(i, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        eyeLeftHd.renderingPathCustomFrameSettings = sourceHd.renderingPathCustomFrameSettings;
                        using (var l = host.BeginEye(0, privateEyeLeft, i, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        eyeRightHd.renderingPathCustomFrameSettings = sourceHd.renderingPathCustomFrameSettings;
                        using (var r = host.BeginEye(1, privateEyeRight, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long beforePrivate = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 12; i < 1012; ++i)
                {
                    using (var pair = host.BeginPair(i, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        eyeLeftHd.renderingPathCustomFrameSettings = sourceHd.renderingPathCustomFrameSettings;
                        using (var l = host.BeginEye(0, privateEyeLeft, i, 80f, 4, 0UL, true, false))
                        {
                            if (eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR))
                                throw new InvalidOperationException("Private Left eye SSR not suppressed");
                            l.CommitLeftEyeIfAuthorized();
                        }
                        eyeRightHd.renderingPathCustomFrameSettings = sourceHd.renderingPathCustomFrameSettings;
                        using (var r = host.BeginEye(1, privateEyeRight, i, 80f, 4, 0UL, true, false))
                        {
                            if (eyeRightHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR))
                                throw new InvalidOperationException("Private Right eye SSR not suppressed");
                        }
                    }
                }
                long afterPrivate = GC.GetAllocatedBytesForCurrentThread();
                check(afterPrivate == beforePrivate,
                    "Expected 0 B allocated across 1,000 private-eye HDRP FrameSettings pairs, got " + (afterPrivate - beforePrivate));
            }

            // 7. Regression: customRenderingSettings flipped false -> true on the SAME camera rescans and suppresses cleanly
            var flipCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var flipHd = new MockHDAdditionalCameraData
            {
                customRenderingSettings = false,
                renderingPathCustomFrameSettings = new MockFrameSettings { Bits = fullHazardBits }
            };
            var flipScanner = new SrpHdrpFrameSettingsScanner(typeof(MockHDAdditionalCameraData), _ => flipHd);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets, null, null, null, null, null, 120, flipScanner))
            {
                // Pair 1: customRenderingSettings is false -> 0 targets registered
                using (var pair1 = host.BeginPair(1, flipCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l1 = host.BeginEye(0, flipCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(host.LastHdrpFrameSettingsScan.TargetsRegistered == 0 && !host.HasActiveHdrpFrameSettingsNeutralization,
                        "Pair 1 with customRenderingSettings=false registers 0 targets");
                }

                // Pair 2: customRenderingSettings flips true on the SAME camera -> must rescan and suppress!
                flipHd.customRenderingSettings = true;
                using (var pair2 = host.BeginPair(2, flipCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l2 = host.BeginEye(0, flipCam, 2, 80f, 4, 0UL, true, false))
                {
                    check(host.HasActiveHdrpFrameSettingsNeutralization &&
                          !flipHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.MotionBlur) &&
                          !flipHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Flipping customRenderingSettings false -> true on same camera triggers rescan and suppresses FrameSettings");
                }
                check(flipHd.renderingPathCustomFrameSettings.Bits == fullHazardBits,
                    "Flipped camera FrameSettings restored cleanly on dispose");
            }

            // 8. Regression: replacing a private eye camera evicts old eye camera registrations so retired eye is never touched
            var replacedEyeLeftV2 = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var eyeLeftV2Hd = new MockHDAdditionalCameraData
            {
                customRenderingSettings = true,
                renderingPathCustomFrameSettings = new MockFrameSettings { Bits = fullHazardBits }
            };
            var replaceScanner = new SrpHdrpFrameSettingsScanner(
                typeof(MockHDAdditionalCameraData),
                c => ReferenceEquals(c, sourceCam) ? (object)sourceHd :
                     ReferenceEquals(c, privateEyeLeft) ? (object)eyeLeftHd :
                     ReferenceEquals(c, replacedEyeLeftV2) ? (object)eyeLeftV2Hd : null);

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets, null, null, null, null, null, 120, replaceScanner))
            {
                // Pair 1: uses privateEyeLeft
                eyeLeftHd.customRenderingSettings = true;
                eyeLeftHd.renderingPathCustomFrameSettings = new MockFrameSettings { Bits = fullHazardBits };
                using (var pair1 = host.BeginPair(1, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l1 = host.BeginEye(0, privateEyeLeft, 1, 80f, 4, 0UL, true, false))
                {
                    check(!eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Initial private eye camera suppressed");
                }

                // Pair 2: privateEyeLeft is retired (arm ThrowOnDisable on it to prove it is NEVER touched again!)
                // and replaced by replacedEyeLeftV2.
                eyeLeftHd.renderingPathCustomFrameSettings.ThrowOnDisableField = MockFrameSettingsField.SSR;
                using (var pair2 = host.BeginPair(2, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l2 = host.BeginEye(0, replacedEyeLeftV2, 2, 80f, 4, 0UL, true, false))
                {
                    check(l2.Active && !host.Faulted,
                        "Retired private eye camera was evicted and never touched when replaced");
                    check(eyeLeftHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Retired private eye camera bits untouched");
                    check(!eyeLeftV2Hd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Replacement private eye camera FrameSettings suppressed cleanly");
                }
                check(eyeLeftV2Hd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                    "Replacement private eye camera FrameSettings restored on dispose");
            }

            // 9. Regression: customRenderingSettings toggled true -> false -> true on the SAME private eye camera
            //    evicts targets when turned OFF (never mutating unused bits or reporting active suppression)
            //    and re-registers cleanly when turned back ON.
            var toggleSourceCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var toggleSourceHd = new MockHDAdditionalCameraData
            {
                customRenderingSettings = false,
                renderingPathCustomFrameSettings = new MockFrameSettings { Bits = fullHazardBits }
            };
            var toggleEyeCam = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var toggleEyeHd = new MockHDAdditionalCameraData
            {
                customRenderingSettings = true,
                renderingPathCustomFrameSettings = new MockFrameSettings { Bits = fullHazardBits }
            };
            var toggleScanner = new SrpHdrpFrameSettingsScanner(
                typeof(MockHDAdditionalCameraData),
                c => ReferenceEquals(c, toggleSourceCam) ? (object)toggleSourceHd :
                     ReferenceEquals(c, toggleEyeCam) ? (object)toggleEyeHd : null);

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets, null, null, null, null, null, 120, toggleScanner))
            {
                // Phase 1: true -> suppressed
                using (var pair1 = host.BeginPair(1, toggleSourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l1 = host.BeginEye(0, toggleEyeCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(host.HasActiveHdrpFrameSettingsNeutralization &&
                          !toggleEyeHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Phase 1 (true): private eye FrameSettings suppressed");
                }
                check(toggleEyeHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                    "Phase 1 (true): private eye FrameSettings restored");

                // Phase 2: true -> false -> targets evicted, unused bits untouched, HasActiveHdrpFrameSettingsNeutralization == false
                toggleEyeHd.customRenderingSettings = false;
                toggleEyeHd.renderingPathCustomFrameSettings.ThrowOnDisableField = MockFrameSettingsField.SSR;
                using (var pair2 = host.BeginPair(2, toggleSourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l2 = host.BeginEye(0, toggleEyeCam, 2, 80f, 4, 0UL, true, false))
                {
                    check(l2.Active && !host.Faulted,
                        "Phase 2 (false): evicted eye targets do not touch unused FrameSettings bits");
                    check(!host.HasActiveHdrpFrameSettingsNeutralization,
                        "Phase 2 (false): HasActiveHdrpFrameSettingsNeutralization is false when customRenderingSettings turned off");
                    check(toggleEyeHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Phase 2 (false): unused SSR bit remains untouched");
                }

                // Phase 3: false -> true -> re-scanned and suppressed cleanly again
                toggleEyeHd.renderingPathCustomFrameSettings.ThrowOnDisableField = MockFrameSettingsField.LitShaderMode;
                toggleEyeHd.customRenderingSettings = true;
                using (var pair3 = host.BeginPair(3, toggleSourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l3 = host.BeginEye(0, toggleEyeCam, 3, 80f, 4, 0UL, true, false))
                {
                    check(host.HasActiveHdrpFrameSettingsNeutralization &&
                          !toggleEyeHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                        "Phase 3 (true again): private eye FrameSettings re-scanned and suppressed");
                }
                check(toggleEyeHd.renderingPathCustomFrameSettings.IsEnabled(MockFrameSettingsField.SSR),
                    "Phase 3 (true again): private eye FrameSettings restored on dispose");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
