using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpLegacyPostProcessChecks
{
    sealed class MockBoolParameter
    {
        bool val;
        public string Name;
        public bool ThrowOnDisable;
        public List<string> MutationLog;

        public MockBoolParameter(bool initial, string name = null, List<string> log = null)
        {
            val = initial;
            Name = name;
            MutationLog = log;
        }

        public bool value
        {
            get => val;
            set
            {
                if (!value && ThrowOnDisable)
                    throw new InvalidOperationException("Simulated PPv2 enabled.value fault on " + Name);
                val = value;
                if (MutationLog != null)
                    MutationLog.Add(Name + "=" + (value ? "1" : "0"));
            }
        }
    }

    abstract class MockPostProcessEffectSettings
    {
        public MockBoolParameter enabled;

        protected MockPostProcessEffectSettings(bool initial, string name, List<string> log = null)
        {
            enabled = new MockBoolParameter(initial, name, log);
        }
    }

    sealed class MotionBlur : MockPostProcessEffectSettings
    {
        public MotionBlur(bool initial, List<string> log = null) : base(initial, "MotionBlur", log) { }
    }

    sealed class Vignette : MockPostProcessEffectSettings
    {
        public Vignette(bool initial, List<string> log = null) : base(initial, "Vignette", log) { }
    }

    sealed class ChromaticAberration : MockPostProcessEffectSettings
    {
        public ChromaticAberration(bool initial, List<string> log = null) : base(initial, "ChromaticAberration", log) { }
    }

    sealed class DepthOfField : MockPostProcessEffectSettings
    {
        public DepthOfField(bool initial, List<string> log = null) : base(initial, "DepthOfField", log) { }
    }

    sealed class LensDistortion : MockPostProcessEffectSettings
    {
        public LensDistortion(bool initial, List<string> log = null) : base(initial, "LensDistortion", log) { }
    }

    sealed class Grain : MockPostProcessEffectSettings
    {
        public Grain(bool initial, List<string> log = null) : base(initial, "Grain", log) { }
    }

    sealed class AmbientOcclusion : MockPostProcessEffectSettings
    {
        public AmbientOcclusion(bool initial, List<string> log = null) : base(initial, "AmbientOcclusion", log) { }
    }

    sealed class ColorGrading : MockPostProcessEffectSettings
    {
        public ColorGrading(bool initial, List<string> log = null) : base(initial, "ColorGrading", log) { }
    }

    sealed class MockPostProcessProfile
    {
        public List<MockPostProcessEffectSettings> settings = new List<MockPostProcessEffectSettings>();
    }

    sealed class MockPostProcessVolume
    {
        public bool isActiveAndEnabled = true;
        public int layer;
        public MockPostProcessProfile sharedProfile;
        internal MockPostProcessProfile m_InternalProfile;
        public int ProfileCloneCalls;

        // Unity's non-cloning internal property mirrors PostProcessVolume.profileRef.
        internal MockPostProcessProfile profileRef => m_InternalProfile != null ? m_InternalProfile : sharedProfile;

        // Unity's cloning `.profile` getter — scanner must NEVER invoke this.
        public MockPostProcessProfile profile
        {
            get
            {
                ++ProfileCloneCalls;
                throw new InvalidOperationException("Scanner must never invoke cloning PostProcessVolume.profile getter");
            }
        }
    }

    sealed class MockPostProcessLayer
    {
        public bool isActiveAndEnabled = true;
        public int volumeLayer = -1;
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            // Built-in RP (currentRenderPipeline == null)
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = null;

            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0.0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(0.032, 1.6, 0.0), Orientation.Identity);
            var leftF = new EyeFrustum(-0.9, 0.85, -0.85, 0.85, 0.05, 250.0);
            var rightF = new EyeFrustum(-0.85, 0.9, -0.85, 0.85, 0.05, 250.0);

            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                CameraType = typeof(Camera)
            };

            var cfg = new SrpCoordinatorConfig(true, true, false, false);

            // 1. All 7 VR-hazardous PPv2 settings suppressed via enabled.value, safe ColorGrading untouched,
            //    exact reverse-order restoration, diagnostics, and volume layer-mask filtering.
            var mutationLog = new List<string>();
            var mb = new MotionBlur(true, mutationLog);
            var vig = new Vignette(true, mutationLog);
            var ca = new ChromaticAberration(true, mutationLog);
            var dof = new DepthOfField(true, mutationLog);
            var ld = new LensDistortion(true, mutationLog);
            var grain = new Grain(true, mutationLog);
            var ao = new AmbientOcclusion(true, mutationLog);
            var colorGrading = new ColorGrading(true, mutationLog);

            var mainProfile = new MockPostProcessProfile();
            mainProfile.settings.Add(mb);
            mainProfile.settings.Add(vig);
            mainProfile.settings.Add(ca);
            mainProfile.settings.Add(dof);
            mainProfile.settings.Add(ld);
            mainProfile.settings.Add(grain);
            mainProfile.settings.Add(ao);
            mainProfile.settings.Add(colorGrading);

            // Filtered-out volume on layer 5 (outside layer mask 1 << 8)
            var excludedMb = new MotionBlur(true);
            var excludedProfile = new MockPostProcessProfile();
            excludedProfile.settings.Add(excludedMb);

            var mainVol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 8, sharedProfile = mainProfile };
            var excludedVol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 5, sharedProfile = excludedProfile };
            var cloningVol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 8, sharedProfile = null };
            var allVolumes = new object[] { mainVol, excludedVol, cloningVol };

            var mainCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var mainLayer = new MockPostProcessLayer { isActiveAndEnabled = true, volumeLayer = 1 << 8 };

            var scanner = new SrpLegacyPostProcessScanner(
                typeof(MockPostProcessLayer),
                typeof(MockPostProcessVolume),
                c => ReferenceEquals(c, mainCam) ? (object)mainLayer : null,
                _ => allVolumes);

            check(scanner.IsBindingValid, "SrpLegacyPostProcessScanner bound MockPostProcessLayer and MockPostProcessVolume cleanly");

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, null, 120, null, scanner))
            {
                using (var pair = host.BeginPair(1, mainCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(pair.Active, "Built-in PPv2 pair started");
                    check(cloningVol.ProfileCloneCalls == 0,
                        "Non-cloning guarantee: PostProcessVolume.profile getter was NEVER invoked");
                    check(host.LastLegacyPostProcessScan.Succeeded &&
                          host.LastLegacyPostProcessScan.VolumesInspected == 2 &&
                          host.LastLegacyPostProcessScan.ProfilesScanned == 1 &&
                          host.LastLegacyPostProcessScan.TargetsRegistered == 7,
                        "Scanned 2 layer-matched volumes, 1 non-null sharedProfile, and registered all 7 hazardous PPv2 settings");

                    using (var left = host.BeginEye(0, mainCam, 1, 80f, 4, 0UL, true, false))
                    {
                        check(left.Active && host.HasActiveLegacyPostProcessNeutralization,
                            "HasActiveLegacyPostProcessNeutralization is true inside active Built-in PPv2 eye scope");
                        check(!mb.enabled.value && !vig.enabled.value && !ca.enabled.value &&
                              !dof.enabled.value && !ld.enabled.value && !grain.enabled.value &&
                              !ao.enabled.value,
                            "All 7 hazardous PPv2 settings suppressed via enabled.value");
                        check(colorGrading.enabled.value, "Safe ColorGrading setting remains enabled");
                        check(excludedMb.enabled.value, "Volume outside PostProcessLayer.volumeLayer remains untouched");

                        SrpCoordinatorDiagnostics diag;
                        check(host.TryReadDiagnostics(out diag), "TryReadDiagnostics succeeded on Built-in PPv2");
                        check(diag.PipelineKind == RenderPipelineKind.BuiltIn &&
                              diag.LegacyPostProcessTargetsRegistered == 7 &&
                              diag.PostFxActiveSuppressed == 7,
                            "Diagnostics reports BuiltIn pipeline, 7 legacyPostFxTargets, and 7 active suppressed");
                        string line = SrpCoordinatorDiagnostics.FormatLine(diag);
                        check(line.IndexOf("legacyPostFxTargets=7", StringComparison.Ordinal) >= 0,
                            "FormatLine includes legacyPostFxTargets=7");
                    }

                    check(!host.HasActiveLegacyPostProcessNeutralization,
                        "HasActiveLegacyPostProcessNeutralization is false after eye scope dispose");
                    check(mb.enabled.value && vig.enabled.value && ca.enabled.value &&
                          dof.enabled.value && ld.enabled.value && grain.enabled.value &&
                          ao.enabled.value,
                        "All 7 hazardous PPv2 settings restored after eye scope dispose");

                    // Verify reverse-order restoration: 7 disables followed by 7 restores in reverse order
                    check(mutationLog.Count == 14 &&
                          mutationLog[0] == "MotionBlur=0" &&
                          mutationLog[6] == "AmbientOcclusion=0" &&
                          mutationLog[7] == "AmbientOcclusion=1" &&
                          mutationLog[13] == "MotionBlur=1",
                        "PPv2 settings restored in exact reverse acquisition order");
                }

                // 2. Zero-alloc hot path across 1,000 stereo pairs
                mb.enabled.MutationLog = null;
                vig.enabled.MutationLog = null;
                ca.enabled.MutationLog = null;
                dof.enabled.MutationLog = null;
                ld.enabled.MutationLog = null;
                grain.enabled.MutationLog = null;
                ao.enabled.MutationLog = null;

                // Warm up one pair after clearing logs
                using (var p = host.BeginPair(2, mainCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, mainCam, 2, 80f, 4, 0UL, true, false)) { }
                    using (var r = host.BeginEye(1, mainCam, 2, 80f, 4, 0UL, true, false)) { }
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 3; i < 1003; ++i)
                {
                    using (var p = host.BeginPair(i, mainCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, mainCam, i, 80f, 4, 0UL, true, false)) { }
                        using (var r = host.BeginEye(1, mainCam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before,
                    "Expected 0 B allocated across 1,000 Built-in PPv2 stereo pairs, got " + (after - before));
            }

            // 3. Already-disabled settings: TargetsRegistered > 0, but HasActiveLegacyPostProcessNeutralization == false
            var disabledProfile = new MockPostProcessProfile();
            disabledProfile.settings.Add(new MotionBlur(false));
            disabledProfile.settings.Add(new Grain(false));
            var disabledVol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 8, sharedProfile = disabledProfile };
            var disabledScanner = new SrpLegacyPostProcessScanner(
                typeof(MockPostProcessLayer),
                typeof(MockPostProcessVolume),
                c => ReferenceEquals(c, mainCam) ? (object)mainLayer : null,
                _ => new object[] { disabledVol });

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, null, 120, null, disabledScanner))
            {
                using (var pair = host.BeginPair(1, mainCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var left = host.BeginEye(0, mainCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(host.LastLegacyPostProcessScan.TargetsRegistered == 2,
                        "Already-disabled PPv2 settings are registered");
                    check(!host.HasActiveLegacyPostProcessNeutralization,
                        "HasActiveLegacyPostProcessNeutralization is false when all PPv2 settings were already disabled");
                }
            }

            // 4. Toggle eviction: PostProcessLayer.isActiveAndEnabled toggled true -> false -> true
            //    on a separate eye camera evicts targets when OFF and re-scans cleanly when ON again.
            var srcCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var eyeCam = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var eyeLayer = new MockPostProcessLayer { isActiveAndEnabled = true, volumeLayer = 1 << 9 };
            var eyeMb = new MotionBlur(true);
            var eyeProfile = new MockPostProcessProfile();
            eyeProfile.settings.Add(eyeMb);
            var eyeVol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 9, sharedProfile = eyeProfile };

            var toggleScanner = new SrpLegacyPostProcessScanner(
                typeof(MockPostProcessLayer),
                typeof(MockPostProcessVolume),
                c => ReferenceEquals(c, eyeCam) ? (object)eyeLayer : null,
                _ => new object[] { eyeVol });

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, null, 120, null, toggleScanner))
            {
                // Phase 1: true -> suppressed
                using (var p1 = host.BeginPair(1, srcCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l1 = host.BeginEye(0, eyeCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(host.HasActiveLegacyPostProcessNeutralization && !eyeMb.enabled.value,
                        "Toggle Phase 1 (true): eye camera PPv2 MotionBlur suppressed");
                }
                check(eyeMb.enabled.value, "Toggle Phase 1 (true): eye camera PPv2 MotionBlur restored");

                // Phase 2: true -> false -> targets evicted, unused setting never mutated
                eyeLayer.isActiveAndEnabled = false;
                eyeMb.enabled.ThrowOnDisable = true;
                using (var p2 = host.BeginPair(2, srcCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l2 = host.BeginEye(0, eyeCam, 2, 80f, 4, 0UL, true, false))
                {
                    check(l2.Active && !host.Faulted,
                        "Toggle Phase 2 (false): evicted PPv2 targets do not touch setting");
                    check(!host.HasActiveLegacyPostProcessNeutralization && eyeMb.enabled.value,
                        "Toggle Phase 2 (false): HasActiveLegacyPostProcessNeutralization is false and setting untouched");
                }

                // Phase 3: false -> true -> re-scanned and suppressed cleanly
                eyeMb.enabled.ThrowOnDisable = false;
                eyeLayer.isActiveAndEnabled = true;
                using (var p3 = host.BeginPair(3, srcCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l3 = host.BeginEye(0, eyeCam, 3, 80f, 4, 0UL, true, false))
                {
                    check(host.HasActiveLegacyPostProcessNeutralization && !eyeMb.enabled.value,
                        "Toggle Phase 3 (true again): eye camera PPv2 MotionBlur re-scanned and suppressed");
                }
                check(eyeMb.enabled.value, "Toggle Phase 3 (true again): restored cleanly");
            }

            // 5. Camera replacement eviction: retired eye camera's PPv2 targets are evicted and never touched again
            var eyeCamV2 = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var eyeLayerV2 = new MockPostProcessLayer { isActiveAndEnabled = true, volumeLayer = 1 << 10 };
            var eyeV2Vignette = new Vignette(true);
            var eyeV2Profile = new MockPostProcessProfile();
            eyeV2Profile.settings.Add(eyeV2Vignette);
            var eyeV2Vol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 10, sharedProfile = eyeV2Profile };

            var replaceScanner = new SrpLegacyPostProcessScanner(
                typeof(MockPostProcessLayer),
                typeof(MockPostProcessVolume),
                c => ReferenceEquals(c, eyeCam) ? (object)eyeLayer :
                     ReferenceEquals(c, eyeCamV2) ? (object)eyeLayerV2 : null,
                _ => new object[] { eyeVol, eyeV2Vol });

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, null, 120, null, replaceScanner))
            {
                eyeLayer.isActiveAndEnabled = true;
                eyeMb.enabled.ThrowOnDisable = false;
                using (var p1 = host.BeginPair(1, srcCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l1 = host.BeginEye(0, eyeCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(!eyeMb.enabled.value, "Initial eye camera PPv2 setting suppressed");
                }

                // Arm ThrowOnDisable on retired eyeCam's volume setting and replace with eyeCamV2
                eyeMb.enabled.ThrowOnDisable = true;
                using (var p2 = host.BeginPair(2, srcCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l2 = host.BeginEye(0, eyeCamV2, 2, 80f, 4, 0UL, true, false))
                {
                    check(l2.Active && !host.Faulted,
                        "Replaced eye camera evicted retired PPv2 targets without touching retired volume");
                    check(eyeMb.enabled.value, "Retired eye camera PPv2 setting remained untouched");
                    check(!eyeV2Vignette.enabled.value && host.HasActiveLegacyPostProcessNeutralization,
                        "Replacement eye camera PPv2 setting suppressed cleanly");
                }
                check(eyeV2Vignette.enabled.value, "Replacement eye camera PPv2 setting restored on dispose");
            }

            // 6. Fault rollback: throwing setter rolls back earlier suppressed PPv2 settings and fails closed
            var faultLog = new List<string>();
            var faultMb = new MotionBlur(true, faultLog);
            var faultVig = new Vignette(true, faultLog);
            faultVig.enabled.ThrowOnDisable = true;
            var faultProfile = new MockPostProcessProfile();
            faultProfile.settings.Add(faultMb);
            faultProfile.settings.Add(faultVig);
            var faultVol = new MockPostProcessVolume { isActiveAndEnabled = true, layer = 8, sharedProfile = faultProfile };

            var faultScanner = new SrpLegacyPostProcessScanner(
                typeof(MockPostProcessLayer),
                typeof(MockPostProcessVolume),
                c => ReferenceEquals(c, mainCam) ? (object)mainLayer : null,
                _ => new object[] { faultVol });

            string faultMsg = null;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, msg => faultMsg = msg, null, null, null, null, 120, null, faultScanner))
            {
                using (var p = host.BeginPair(1, mainCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, mainCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(!l.Active && host.Faulted, "Faulting PPv2 setter trips fail-closed host fault");
                    check(!host.HasActiveLegacyPostProcessNeutralization,
                        "HasActiveLegacyPostProcessNeutralization is false after fault");
                    check(faultMb.enabled.value,
                        "Previously suppressed PPv2 MotionBlur rolled back to true on mid-scope fault");
                    check(!string.IsNullOrEmpty(faultMsg), "Fail-closed warning logged on PPv2 fault");
                }
            }

            // 7. Regression: when BOTH sharedProfile and an existing runtime profile (m_InternalProfile)
            //    are present on a PostProcessVolume, prefer the runtime profile without touching
            //    sharedProfile or invoking the cloning `.profile` getter.
            var sharedMb = new MotionBlur(true);
            sharedMb.enabled.ThrowOnDisable = true; // Proves sharedProfile is NEVER mutated!
            var sharedProfile = new MockPostProcessProfile();
            sharedProfile.settings.Add(sharedMb);

            var runtimeMb = new MotionBlur(true);
            var runtimeProfile = new MockPostProcessProfile();
            runtimeProfile.settings.Add(runtimeMb);

            var dualProfileVol = new MockPostProcessVolume
            {
                isActiveAndEnabled = true,
                layer = 8,
                sharedProfile = sharedProfile,
                m_InternalProfile = runtimeProfile
            };

            var dualScanner = new SrpLegacyPostProcessScanner(
                typeof(MockPostProcessLayer),
                typeof(MockPostProcessVolume),
                c => ReferenceEquals(c, mainCam) ? (object)mainLayer : null,
                _ => new object[] { dualProfileVol });

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, null, 120, null, dualScanner))
            {
                using (var p = host.BeginPair(1, mainCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, mainCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(l.Active && !host.Faulted,
                        "Volume with both runtime profile and sharedProfile neutralized without mutating sharedProfile");
                    check(dualProfileVol.ProfileCloneCalls == 0,
                        "Dual-profile volume never invoked cloning `.profile` getter");
                    check(!runtimeMb.enabled.value && host.HasActiveLegacyPostProcessNeutralization,
                        "Active runtime profile MotionBlur was suppressed");
                    check(sharedMb.enabled.value,
                        "sharedProfile asset MotionBlur remained completely untouched");
                }
                check(runtimeMb.enabled.value,
                    "Active runtime profile MotionBlur restored cleanly on dispose");
                check(sharedMb.enabled.value,
                    "sharedProfile asset remained untouched after dispose");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
