using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpVolumePostFxChecks
{
    class MockVolumeComponent
    {
        public bool active = true;
    }

    sealed class MotionBlur : MockVolumeComponent { }
    sealed class Vignette : MockVolumeComponent { }
    sealed class ChromaticAberration : MockVolumeComponent { }
    sealed class DepthOfField : MockVolumeComponent { }
    sealed class LensDistortion : MockVolumeComponent { }
    sealed class FilmGrain : MockVolumeComponent { }
    sealed class ScreenSpaceReflection : MockVolumeComponent { }
    sealed class Tonemapping : MockVolumeComponent { }

    sealed class ThrowingLensDistortion
    {
        bool state = true;
        public bool ThrowOnDisable;
        public bool active
        {
            get => state;
            set
            {
                state = value;
                if (!value && ThrowOnDisable)
                    throw new InvalidOperationException("Simulated VolumeComponent disable throw");
            }
        }
    }

    sealed class MockVolumeProfile
    {
        public List<object> components = new List<object>();
    }

    sealed class MockVolume
    {
        public bool isActiveAndEnabled { get; set; } = true;
        public MockVolumeProfile sharedProfile { get; set; }
        public int CloningProfileReads { get; private set; }
        public MockVolumeProfile profile
        {
            get { ++CloningProfileReads; return sharedProfile; }
        }
    }

    sealed class CloningOnlyVolume
    {
        public bool isActiveAndEnabled { get; set; } = true;
        public int CloningProfileReads { get; private set; }
        public MockVolumeProfile profile
        {
            get { ++CloningProfileReads; return new MockVolumeProfile(); }
        }
    }

    static class MockHdrpManager
    {
        public struct Context { }
        public static event Action<Context, Camera> beginCameraRendering;
        public static event Action<Context, Camera> endCameraRendering;

        public static void FireBegin(Camera cam) => beginCameraRendering?.Invoke(default(Context), cam);
        public static void FireEnd(Camera cam) => endCameraRendering?.Invoke(default(Context), cam);
    }

    sealed class MockHdrpAsset { }

    static SrpBindingTargets CreateTargets()
    {
        return new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            RenderPipelineManagerType = typeof(MockHdrpManager),
            CameraType = typeof(Camera)
        };
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockHdrpAsset();

            var motionBlur = new MotionBlur();
            var vignette = new Vignette();
            var chromatic = new ChromaticAberration();
            var dof = new DepthOfField();
            var distortion = new LensDistortion();
            var grain = new FilmGrain();
            var ssr = new ScreenSpaceReflection();
            var tonemapping = new Tonemapping();

            var profile = new MockVolumeProfile();
            profile.components.Add(motionBlur);
            profile.components.Add(vignette);
            profile.components.Add(chromatic);
            profile.components.Add(dof);
            profile.components.Add(distortion);
            profile.components.Add(grain);
            profile.components.Add(ssr);
            profile.components.Add(tonemapping);

            var activeVolume = new MockVolume { isActiveAndEnabled = true, sharedProfile = profile };
            var disabledVolume = new MockVolume { isActiveAndEnabled = false, sharedProfile = new MockVolumeProfile() };
            var volumes = new object[] { activeVolume, disabledVolume };

            var scanner = new SrpVolumePostFxScanner(
                new[] { typeof(MockVolume) },
                t => t == typeof(MockVolume) ? volumes : new object[0]);

            var cfg = new SrpCoordinatorConfig(true, true, false, false);
            var sourceCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var hdrpLeftEyeCam = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var hdrpRightEyeCam = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };

            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, scanner))
            {
                check(!host.HasVerifiedUrpPostFxNeutralization,
                    "HasVerifiedUrpPostFxNeutralization is false outside an active eye scope");

                using (var pair = host.BeginPair(1, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(pair.Active, "Pair active");
                    check(host.LastVolumeScan.Succeeded && host.LastVolumeScan.VolumesInspected == 1 &&
                          host.LastVolumeScan.ProfilesScanned == 1 && host.LastVolumeScan.HazardsRegistered == 7,
                        "Scanned 1 active volume, 1 profile, 7 VR-breaking VolumeComponents (skipping Tonemapping & disabled volume)");
                    check(activeVolume.CloningProfileReads == 0,
                        "Scanner used sharedProfile without touching cloning profile getter (no Unity clone leak)");
                    check(!host.HasVerifiedUrpPostFxNeutralization && !host.HasActiveVolumeNeutralization,
                        "Neutralization flags remain false before BeginEye");

                    // HDRP private Left eye camera
                    using (var left = host.BeginEye(0, hdrpLeftEyeCam, 1, 80f, 4, 0UL, true, false))
                    {
                        check(left.Active && host.HasActiveVolumeNeutralization,
                            "Active Volume neutralization is true strictly inside active eye scope with scanned hazards");
                        check(!host.HasVerifiedUrpPostFxNeutralization,
                            "HasVerifiedUrpPostFxNeutralization remains conservatively false (fail-closed URP guard)");
                        check(!motionBlur.active && !vignette.active && !chromatic.active &&
                              !dof.active && !distortion.active && !grain.active && !ssr.active,
                            "All 7 VR-breaking VolumeComponents suppressed during HDRP Left eye");
                        check(tonemapping.active, "Safe Tonemapping VolumeComponent untouched");

                        MockHdrpManager.FireBegin(hdrpLeftEyeCam);
                        left.CommitLeftEyeIfAuthorized();
                        MockHdrpManager.FireEnd(hdrpLeftEyeCam);
                    }

                    check(!host.HasVerifiedUrpPostFxNeutralization && !host.HasActiveVolumeNeutralization,
                        "Neutralization flags revert to false immediately after EyeScope.Dispose()");
                    check(motionBlur.active && vignette.active && chromatic.active &&
                          dof.active && distortion.active && grain.active && ssr.active && tonemapping.active,
                        "All 7 VolumeComponents restored after HDRP Left eye");
                    check(host.Coordinator.LastEyeSummary.CameraBeginCallbacks == 1 &&
                          host.Coordinator.LastEyeSummary.CameraEndCallbacks == 1,
                        "HDRP private Left eye camera callbacks observed by chokepoint");

                    // HDRP private Right eye camera
                    using (var right = host.BeginEye(1, hdrpRightEyeCam, 1, 80f, 4, 0UL, true, false))
                    {
                        check(right.Active && host.HasActiveVolumeNeutralization && !host.HasVerifiedUrpPostFxNeutralization,
                            "Active Volume neutralization on HDRP Right eye while URP guard stays fail-closed");
                        check(!vignette.active && !dof.active && !grain.active, "VolumeComponents suppressed on Right eye");
                        MockHdrpManager.FireBegin(hdrpRightEyeCam);
                        MockHdrpManager.FireEnd(hdrpRightEyeCam);
                    }
                    check(vignette.active && dof.active && grain.active, "VolumeComponents restored after Right eye");
                    check(host.Coordinator.CullSession.SharedCullHits == 0 &&
                          host.Coordinator.ShadowController.ShadowPassesSaved == 0,
                        "Zero false cull/shadow reuse receipts when sinks are unwired");
                }

                // Zero-allocation hot path across 1,000 HDRP stereo pairs with 7 live VolumeComponents!
                for (int i = 2; i < 12; ++i)
                {
                    using (var pair = host.BeginPair(i, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, hdrpLeftEyeCam, i, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, hdrpRightEyeCam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 12; i < 1012; ++i)
                {
                    using (var pair = host.BeginPair(i, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, hdrpLeftEyeCam, i, 80f, 4, 0UL, true, false))
                        {
                            if (vignette.active || dof.active || grain.active)
                                throw new InvalidOperationException("VolumeComponent not suppressed");
                            l.CommitLeftEyeIfAuthorized();
                        }
                        using (var r = host.BeginEye(1, hdrpRightEyeCam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B hot-path allocations across 1,000 Volume stereo pairs, got " + (after - before));
            }

            // Fault rollback test: throwing VolumeComponent rolls back prior VolumeComponents & revokes verified status
            var throwingDistortion = new ThrowingLensDistortion { ThrowOnDisable = true };
            var faultProfile = new MockVolumeProfile();
            faultProfile.components.Add(vignette);
            faultProfile.components.Add(throwingDistortion);
            var faultVolumes = new object[] { new MockVolume { isActiveAndEnabled = true, sharedProfile = faultProfile } };
            var faultScanner = new SrpVolumePostFxScanner(new[] { typeof(MockVolume) }, _ => faultVolumes);

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, faultScanner))
            {
                using (var pair = host.BeginPair(99, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var left = host.BeginEye(0, hdrpLeftEyeCam, 99, 80f, 4, 0UL, true, false))
                {
                    check(!left.Active && !host.HasVerifiedUrpPostFxNeutralization,
                        "Faulted BeginEye fails closed and revokes HasVerifiedUrpPostFxNeutralization");
                }
                check(host.Faulted && vignette.active && throwingDistortion.active,
                    "All VolumeComponents rolled back cleanly on fault");
            }

            // Regression 1: Zero-profile scan MUST NOT claim verified or active Volume neutralization
            var emptyScanner = new SrpVolumePostFxScanner(new[] { typeof(MockVolume) }, _ => new object[0]);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, emptyScanner))
            {
                using (var pair = host.BeginPair(100, sourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var left = host.BeginEye(0, hdrpLeftEyeCam, 100, 80f, 4, 0UL, true, false))
                {
                    check(left.Active, "Empty volume scan still renders cleanly");
                    check(host.LastVolumeScan.ProfilesScanned == 0, "Zero profiles scanned");
                    check(!host.HasVerifiedUrpPostFxNeutralization && !host.HasActiveVolumeNeutralization,
                        "Zero-profile scan never sets HasVerifiedUrpPostFxNeutralization or HasActiveVolumeNeutralization");
                }
            }

            // Regression 2: A Volume exposing ONLY a cloning `profile` getter MUST NOT be invoked
            var cloningOnly = new CloningOnlyVolume();
            var cloningScanner = new SrpVolumePostFxScanner(
                new[] { typeof(CloningOnlyVolume) },
                _ => new object[] { cloningOnly });
            check(cloningScanner.BoundVolumeTypeCount == 0,
                "Volume type exposing only cloning `profile` getter is not bound");
            var cloningScan = cloningScanner.ScanAndRegister(new PostFxNeutralizer(SrpVolumePostFxScanner.DefaultVolumeHazards));
            check(!cloningScan.Succeeded && cloningOnly.CloningProfileReads == 0,
                "Cloning `profile` getter is never invoked");
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
