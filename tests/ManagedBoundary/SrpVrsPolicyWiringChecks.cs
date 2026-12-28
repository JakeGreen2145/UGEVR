using System;
using System.Collections.Generic;
using Ugevr;

static class SrpVrsPolicyWiringChecks
{
    sealed class FakeWiringVrsTransport : ID3D12FoveatedVrsAbiTransport
    {
        public uint ActivePreset;
        public uint LastPreparedPreset;
        public int InitializeCalls;
        public int PrepareCalls;
        public int BindCalls;
        public bool Initialized;

        public uint GetAbiVersion() => D3D12FoveatedVrsBridge.AbiVersion;

        public int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config)
        {
            ++InitializeCalls;
            ActivePreset = config.Preset;
            Initialized = true;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
        {
            if (!Initialized) return D3D12FoveatedVrsBridge.StatusNotActive;
            ++PrepareCalls;
            LastPreparedPreset = ActivePreset;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
        {
            if (!Initialized) return D3D12FoveatedVrsBridge.StatusNotActive;
            ++BindCalls;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
        {
            remainingInFlight = 0UL;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int DiscardPendingEyeUpload(uint eyeIndex) => D3D12FoveatedVrsBridge.StatusOk;
        public int InvalidateEye(uint eyeIndex) => Initialized ? D3D12FoveatedVrsBridge.StatusOk : D3D12FoveatedVrsBridge.StatusNotActive;

        public int Shutdown(ulong completedFenceValue)
        {
            Initialized = false;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int ReadDiagnostics(ref D3D12VrsDiagnostics outDiagnostics)
        {
            outDiagnostics.Preset = ActivePreset;
            outDiagnostics.Active = Initialized ? 1u : 0u;
            outDiagnostics.Tier2Supported = 1u;
            outDiagnostics.TileSize = 16u;
            outDiagnostics.InFlightResources = 0UL;
            return D3D12FoveatedVrsBridge.StatusOk;
        }
    }

    static SrpCoordinatorRuntimeHost CreateSrpHost(bool enableFoveation, bool enableQuality = true)
    {
        var cfg = new SrpCoordinatorConfig(
            enabled: true,
            neutralizePostFx: false,
            sharedStereoCulling: false,
            stereoShadowReuse: false,
            enableQualityPresetController: enableQuality,
            enableFoveationPolicyAdapter: enableFoveation);

        var quality = enableQuality
            ? new SrpStereoQualityPresetController(new SrpStereoQualityPresetConfig(
                enabled: true,
                initialPreset: SrpStereoQualityPreset.Balanced,
                targetRefreshHz: 90f,
                minRenderScale: 0.70f,
                maxRenderScale: 1.00f,
                stepDownHysteresisFrames: 2,
                stepUpHysteresisFrames: 2))
            : null;

        var foveation = enableFoveation
            ? new SrpStereoFoveationPolicyAdapter(new SrpStereoFoveationPolicyConfig(
                enabled: true,
                initialAggressiveness: SrpFoveationAggressiveness.Balanced,
                escalateHysteresisFrames: 2,
                relaxHysteresisFrames: 2))
            : null;

        return SrpCoordinatorRuntimeHost.CreateForTargets(
            cfg,
            new SrpBindingTargets(),
            qualityPresetController: quality,
            foveationPolicyAdapter: foveation);
    }

    static void CheckIndependentWindows(Action<bool, string> check)
    {
        using var host = SrpCoordinatorRuntimeHost.CreateForTargets(
            new SrpCoordinatorConfig(true, false, false, false,
                enableQualityPresetController: true, enableFoveationPolicyAdapter: true),
            new SrpBindingTargets(),
            qualityPresetController: new SrpStereoQualityPresetController(new SrpStereoQualityPresetConfig(
                true, targetRefreshHz: 100, emaAlpha: 1, stepDownHysteresisFrames: 3, stepUpHysteresisFrames: 2)),
            foveationPolicyAdapter: new SrpStereoFoveationPolicyAdapter(new SrpStereoFoveationPolicyConfig(
                true, escalateHysteresisFrames: 2, relaxHysteresisFrames: 3)));

        void Sample(float ms, float scale, SrpFoveationTier tier) =>
            check(host.TryRecordStereoFrameTimeMs(ms, out var quality) && quality.RenderScale == scale &&
                host.LastFoveationTier == tier, "Quality and foveation require independent uninterrupted windows");

        Sample(12, 1, SrpFoveationTier.Subtle);
        Sample(8, 1, SrpFoveationTier.Subtle); // Deadband breaks both streaks.
        Sample(12, 1, SrpFoveationTier.Subtle);
        Sample(12, 1, SrpFoveationTier.Balanced);
        Sample(12, .95f, SrpFoveationTier.Balanced);
        Sample(4, .95f, SrpFoveationTier.Balanced);
        Sample(4, 1, SrpFoveationTier.Balanced);
        Sample(4, 1, SrpFoveationTier.Subtle);
    }

    public static void Run(Action<bool, string> check)
    {
        CheckIndependentWindows(check);
        // 1. Opt-in env parsing defaults to OFF
        check(!SrpVrsPolicyWiring.IsEnvOptInEnabled(_ => null),
            "UGEVR_SRP_DYNAMIC_VRS defaults to false when unset");
        check(!SrpVrsPolicyWiring.IsEnvOptInEnabled(_ => "0") &&
              !SrpVrsPolicyWiring.IsEnvOptInEnabled(_ => "false"),
            "UGEVR_SRP_DYNAMIC_VRS=0/false stays disabled");
        check(SrpVrsPolicyWiring.IsEnvOptInEnabled(k => k == SrpVrsPolicyWiring.EnvEnableDynamicVrs ? "1" : null) &&
              SrpVrsPolicyWiring.IsEnvOptInEnabled(k => k == SrpVrsPolicyWiring.EnvEnableDynamicVrs ? "true" : null) &&
              SrpVrsPolicyWiring.IsEnvOptInEnabled(k => k == SrpVrsPolicyWiring.EnvEnableDynamicVrs ? "yes" : null),
            "UGEVR_SRP_DYNAMIC_VRS=1/true/yes enables dynamic VRS wiring");

        check(SrpVrsPolicyWiring.IsEnabled(FoveatedRenderingPreset.Conservative, _ => null) &&
              !SrpVrsPolicyWiring.IsEnabled(FoveatedRenderingPreset.Performance, _ => "0"),
            "Configured preset enables policy with explicit environment veto");
        using (var srp = CreateSrpHost(enableFoveation: true, enableQuality: true))
        using (var nv = D3D11NvapiVrsRuntimeHost.TryStart(FoveatedRenderingPreset.Performance, true, null))
        using (var policy = SrpVrsPolicyWiring.TryCreateForSink(true, srp, nv, "openvr"))
        {
            check(policy != null && policy.Active && policy.Tick() && policy.Bridge.HasAppliedTier,
                "D3D11 host accepts an SRP decision before the first eye");
        }

        // 2. Disabled TryCreate allocates 0 B and logs nothing across 1,000 calls
        int disabledLogCount = 0;
        Action<string> countLogs = _ => ++disabledLogCount;
        long beforeDisabled = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var w = SrpVrsPolicyWiring.TryCreate(false, null, null, "openvr", countLogs, countLogs);
            if (w != null)
                throw new InvalidOperationException("Disabled SrpVrsPolicyWiring.TryCreate must return null");
        }
        long afterDisabled = GC.GetAllocatedBytesForCurrentThread();
        check(afterDisabled == beforeDisabled && disabledLogCount == 0,
            "Disabled SrpVrsPolicyWiring.TryCreate allocates 0 B and logs nothing across 1,000 calls, got " + (afterDisabled - beforeDisabled));

        // 3. Fail-closed refusal diagnostics when SRP host, foveation policy, or VRS host is absent/inactive
        var warnings = new List<string>();
        var infos = new List<string>();

        check(SrpVrsPolicyWiring.TryCreate(true, null, null, "openvr", infos.Add, warnings.Add) == null &&
              warnings.Count == 1 &&
              warnings[0].Contains("reason=srp_host_inactive") &&
              warnings[0].Contains("route=openvr"),
            "Missing SRP coordinator fails closed with srp_host_inactive diagnostic");

        using (var srpNoQuality = CreateSrpHost(enableFoveation: true, enableQuality: false))
        {
            warnings.Clear();
            check(SrpVrsPolicyWiring.TryCreate(true, srpNoQuality, null, "openvr", infos.Add, warnings.Add) == null &&
                  warnings.Count == 1 &&
                  warnings[0].Contains("reason=srp_quality_preset_disabled") &&
                  warnings[0].Contains("route=openvr"),
                "SRP coordinator without QualityPresetController fails closed with srp_quality_preset_disabled");
        }

        using (var srpNoFov = CreateSrpHost(enableFoveation: false, enableQuality: true))
        {
            warnings.Clear();
            check(SrpVrsPolicyWiring.TryCreate(true, srpNoFov, null, "openxr", infos.Add, warnings.Add) == null &&
                  warnings.Count == 1 &&
                  warnings[0].Contains("reason=srp_foveation_policy_disabled") &&
                  warnings[0].Contains("route=openxr"),
                "SRP coordinator without FoveationPolicyAdapter fails closed with srp_foveation_policy_disabled");
        }

        using (var srpWithFov = CreateSrpHost(enableFoveation: true, enableQuality: true))
        {
            warnings.Clear();
            check(SrpVrsPolicyWiring.TryCreate(true, srpWithFov, null, "openvr", infos.Add, warnings.Add) == null &&
                  warnings.Count == 1 &&
                  warnings[0].Contains("reason=vrs_host_inactive"),
                "Missing D3D12 VRS host fails closed with vrs_host_inactive");
        }

        // 4. OpenVR route: 1,000 steady-state 0 B ticks + preset transition propagation + Disabled suspension
        using (var srpHost = CreateSrpHost(enableFoveation: true, enableQuality: true))
        {
            var openVrTransport = new FakeWiringVrsTransport();
            var openVrVrs = D3D12FoveatedVrsRuntimeHost.TryStartForOpenVrRoute(
                true,
                true,
                new IntPtr(0x1234),
                1u, // Subtle
                openVrTransport,
                null,
                null);
            check(openVrVrs != null && openVrVrs.Active && openVrTransport.ActivePreset == 1u,
                "OpenVR VRS host started at Subtle (Preset=1)");

            infos.Clear();
            warnings.Clear();
            using (var wiring = SrpVrsPolicyWiring.TryCreate(true, srpHost, openVrVrs, "openvr", infos.Add, warnings.Add))
            {
                check(wiring != null &&
                      wiring.Active &&
                      wiring.Route == "openvr" &&
                      infos.Count == 1 &&
                      infos[0].Contains("SRP_DYNAMIC_VRS_ENABLED route=openvr") &&
                      infos[0].Contains("applyMode=PresetOnly") &&
                      warnings.Count == 0,
                    "OpenVR SrpVrsPolicyWiring created cleanly with PresetOnly diagnostic");

                // Initial Balanced aggressiveness starts at Subtle (Preset=1): first tick latches tier
                check(wiring.Tick() &&
                      wiring.Bridge.HasAppliedTier &&
                      wiring.Bridge.AppliedTier == SrpFoveationTier.Subtle &&
                      openVrTransport.ActivePreset == 1u,
                    "First OpenVR tick applies initial Subtle tier");

                int initCallsBeforeSteady = openVrTransport.InitializeCalls;
                long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i)
                {
                    if (!wiring.Tick())
                        throw new InvalidOperationException("Steady-state OpenVR wiring tick failed at " + i);
                }
                long afterSteady = GC.GetAllocatedBytesForCurrentThread();
                var steadyDiag = wiring.ReadDiagnostics();
                check(afterSteady == beforeSteady &&
                      openVrTransport.InitializeCalls == initCallsBeforeSteady &&
                      steadyDiag.TotalTicks == 1001 &&
                      steadyDiag.ForwardedTicks == 1001 &&
                      steadyDiag.FailedTicks == 0 &&
                      steadyDiag.Bridge.AppliedTransitions == 1 &&
                      steadyDiag.Bridge.SkippedUnchanged == 1000,
                    "OpenVR wiring allocates 0 B and makes 0 redundant VRS calls across 1,000 steady-state ticks, got " + (afterSteady - beforeSteady));

                // Drive OverBudget frame times into SrpCoordinatorRuntimeHost -> escalates Subtle -> Balanced -> Aggressive
                SrpStereoQualityRecommendation rec;
                for (int i = 0; i < 12; ++i)
                {
                    srpHost.TryRecordStereoFrameTimeMs(18.0f, out rec);
                }
                check(srpHost.LastFoveationTier == SrpFoveationTier.Balanced ||
                      srpHost.LastFoveationTier == SrpFoveationTier.Aggressive,
                    "Sustained OverBudget frame times escalated SRP foveation tier");

                var expectedTier = srpHost.LastFoveationTier;
                var eyeInput = new D3D12VrsPrepareEyeInput
                {
                    EyeIndex = 0u,
                    RenderWidth = 1920u,
                    RenderHeight = 1920u,
                    UploadCompletionFenceValue = 1UL,
                };
                check(wiring.Tick() &&
                      wiring.Bridge.AppliedTier == expectedTier &&
                      openVrTransport.ActivePreset == (uint)expectedTier &&
                      openVrVrs.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
                      openVrTransport.LastPreparedPreset == (uint)expectedTier,
                    "OpenVR wiring propagates escalated SRP foveation tier into D3D12VrsRuntimeHost PrepareEye()");

                // Switch aggressiveness to Off -> Disabled suspends VRS PrepareEye()
                check(srpHost.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Off) &&
                      srpHost.CurrentFoveationDecision.Tier == SrpFoveationTier.Disabled,
                    "Setting aggressiveness Off produces Disabled decision");
                check(wiring.Tick() &&
                      wiring.Bridge.AppliedTier == SrpFoveationTier.Disabled &&
                      openVrVrs.PolicySuspended &&
                      !openVrVrs.PrepareEye(new IntPtr(0x5678), ref eyeInput),
                    "OpenVR wiring propagates Disabled tier to suspend VRS host");

                // Switch aggressiveness to Aggressive -> re-enables VRS at Balanced/Aggressive
                check(srpHost.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Aggressive) &&
                      wiring.Tick() &&
                      !openVrVrs.PolicySuspended &&
                      openVrVrs.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
                      openVrTransport.LastPreparedPreset == (uint)srpHost.LastFoveationTier,
                    "OpenVR wiring re-enables VRS host cleanly when aggressiveness switches to Aggressive");
            }

            check(openVrVrs.TryShutdown("test_complete"), "OpenVR VRS host shut down cleanly");
        }

        // 5. OpenXR route: 1,000 steady-state 0 B ticks + Reset() retry + teardown on VRS/SRP shutdown
        using (var srpHost = CreateSrpHost(enableFoveation: true, enableQuality: true))
        {
            var openXrTransport = new FakeWiringVrsTransport();
            var prereqs = new D3D12FoveatedVrsPrerequisites
            {
                D3D12Device = new IntPtr(0x2345),
                Preset = 2u, // Balanced
            };
            var openXrVrs = D3D12FoveatedVrsRuntimeHost.TryStart(true, prereqs, openXrTransport, null, null);
            check(openXrVrs != null && openXrVrs.Active, "OpenXR VRS host started cleanly");

            infos.Clear();
            warnings.Clear();
            var xrWiring = SrpVrsPolicyWiring.TryCreate(true, srpHost, openXrVrs, "openxr", infos.Add, warnings.Add);
            check(xrWiring != null && xrWiring.Active && xrWiring.Route == "openxr",
                "OpenXR SrpVrsPolicyWiring created cleanly");

            check(xrWiring.Tick(), "First OpenXR tick succeeds");
            long beforeXr = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i)
            {
                if (!xrWiring.Tick())
                    throw new InvalidOperationException("Steady-state OpenXR wiring tick failed at " + i);
            }
            long afterXr = GC.GetAllocatedBytesForCurrentThread();
            check(afterXr == beforeXr && xrWiring.ReadDiagnostics().Bridge.SkippedUnchanged == 1000,
                "OpenXR wiring allocates 0 B across 1,000 steady-state ticks, got " + (afterXr - beforeXr));

            // Reset clears counters & re-applies cleanly on next tick
            xrWiring.Reset();
            var resetDiag = xrWiring.ReadDiagnostics();
            check(resetDiag.TotalTicks == 0 &&
                  !resetDiag.Bridge.HasAppliedTier &&
                  xrWiring.Tick() &&
                  xrWiring.ReadDiagnostics().Bridge.AppliedTransitions == 1,
                "Reset() clears wiring counters and re-applies tier on next Tick()");

            // Shutdown VRS host -> Tick() fails closed with one-shot warning and 0 B on subsequent ticks
            check(openXrVrs.TryShutdown("openxr_stop"), "OpenXR VRS host shut down");
            warnings.Clear();
            check(!xrWiring.Tick() &&
                  !xrWiring.Active &&
                  warnings.Count == 1 &&
                  warnings[0].Contains("SRP_DYNAMIC_VRS_SUSPENDED route=openxr reason=vrs_host_inactive"),
                "VRS host shutdown suspends wiring with one-shot warning");

            long beforeSuspended = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; ++i)
            {
                if (xrWiring.Tick())
                    throw new InvalidOperationException("Suspended OpenXR wiring must return false");
            }
            long afterSuspended = GC.GetAllocatedBytesForCurrentThread();
            check(afterSuspended == beforeSuspended && warnings.Count == 1,
                "Repeated suspended ticks after VRS shutdown allocate 0 B and do not spam warnings, got " + (afterSuspended - beforeSuspended));

            // Dispose SRP host -> Tick() fails closed with one-shot srp_host_inactive warning and 0 B thereafter
            srpHost.Dispose();
            warnings.Clear();
            check(!xrWiring.Tick() &&
                  warnings.Count == 1 &&
                  warnings[0].Contains("SRP_DYNAMIC_VRS_SUSPENDED route=openxr reason=srp_host_inactive") &&
                  xrWiring.ReadDiagnostics().SrpUnavailableTicks == 1,
                "SRP host disposal suspends wiring with one-shot srp_host_inactive warning");

            long beforeSrpDead = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; ++i)
            {
                if (xrWiring.Tick())
                    throw new InvalidOperationException("Wiring with disposed SRP host must return false");
            }
            long afterSrpDead = GC.GetAllocatedBytesForCurrentThread();
            check(afterSrpDead == beforeSrpDead && warnings.Count == 1,
                "Repeated ticks after SRP disposal allocate 0 B and do not spam warnings, got " + (afterSrpDead - beforeSrpDead));

            // Dispose wiring: idempotent, emits one-shot diagnostic summary, preserves final counters, 0 B post-dispose ticks
            infos.Clear();
            xrWiring.Dispose();
            xrWiring.Dispose();
            var disposedDiag = xrWiring.ReadDiagnostics();
            check(xrWiring.Disposed &&
                  !xrWiring.Active &&
                  xrWiring.Bridge == null &&
                  infos.Count == 1 &&
                  infos[0].Contains("SRP_DYNAMIC_VRS route=openxr") &&
                  infos[0].Contains("disposed=true") &&
                  disposedDiag.Disposed &&
                  disposedDiag.SrpUnavailableTicks == 101,
                "Dispose() is idempotent, emits one-shot summary, clears references, and preserves final counters");

            long beforePostDispose = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; ++i)
            {
                if (xrWiring.Tick())
                    throw new InvalidOperationException("Disposed wiring must return false");
                xrWiring.Reset();
            }
            long afterPostDispose = GC.GetAllocatedBytesForCurrentThread();
            check(afterPostDispose == beforePostDispose,
                "Post-dispose Tick()/Reset() allocates 0 B, got " + (afterPostDispose - beforePostDispose));
        }

        // 6. Throwing log callbacks are safely isolated
        using (var srpHost = CreateSrpHost(enableFoveation: true, enableQuality: true))
        {
            var t = new FakeWiringVrsTransport();
            var vrs = D3D12FoveatedVrsRuntimeHost.TryStart(
                true,
                new D3D12FoveatedVrsPrerequisites { D3D12Device = new IntPtr(0x3456), Preset = 1u },
                t,
                null,
                null);
            Action<string> throwingLog = _ => throw new InvalidOperationException("Simulated logger throw");
            using (var w = SrpVrsPolicyWiring.TryCreate(true, srpHost, vrs, "openvr", throwingLog, throwingLog))
            {
                check(w != null && w.Active && w.Tick(),
                    "Throwing log callbacks do not break TryCreate(), Tick(), or Dispose()");
            }
            vrs.TryShutdown("test_complete");
        }

        // 7. End-to-end active stereo-frame work timing regression (injectable clock):
        //    - Paced 90 Hz stream (11.111 ms inter-frame cadence = 3.5 ms active render work + 7.611 ms
        //      runtime pacing/vsync idle wait) stays Optimal and NEVER falsely escalates VRS.
        //    - Slow active work (18.0 ms) drives policy escalation into VRS Preset=2 (observed by PrepareEye()).
        //    - Fast active work (4.0 ms + 7.111 ms idle) drives relaxation back to Disabled.
        //    - 1,000 steady-state BeginStereoFrameWork/CompleteStereoFrameWork/Tick cycles allocate 0 B.
        using (var srpHost = CreateSrpHost(enableFoveation: true, enableQuality: true))
        {
            var timingTransport = new FakeWiringVrsTransport();
            var timingVrs = D3D12FoveatedVrsRuntimeHost.TryStart(
                true,
                new D3D12FoveatedVrsPrerequisites { D3D12Device = new IntPtr(0x4567), Preset = 1u },
                timingTransport,
                null,
                null);
            check(timingVrs != null && timingVrs.Active && timingTransport.ActivePreset == 1u,
                "Timing regression VRS host started at Subtle (Preset=1)");

            long fakeClockTicks = 100000L;
            const long fakeFreq = 1000000L; // 1,000 ticks = 1.0 ms
            Func<long> clock = () => fakeClockTicks;

            using (var timingWiring = SrpVrsPolicyWiring.TryCreate(
                true,
                srpHost,
                timingVrs,
                "openxr",
                null,
                null,
                clock,
                fakeFreq))
            {
                check(timingWiring != null && timingWiring.Active,
                    "Timing regression wiring created cleanly with injectable clock");

                // Unbracketed or cancelled work must not record a sample
                check(!timingWiring.CompleteStereoFrameWork() &&
                      timingWiring.ReadDiagnostics().RecordedFrameSamples == 0,
                    "CompleteStereoFrameWork() without BeginStereoFrameWork() returns false and records nothing");

                using (new StereoFrameWork(timingWiring))
                    fakeClockTicks += 20000L;
                check(!timingWiring.CompleteStereoFrameWork() &&
                      timingWiring.ReadDiagnostics().RecordedFrameSamples == 0 &&
                      timingWiring.Tick() &&
                      timingTransport.ActivePreset == 1u,
                    "Cancelled stereo work bracket records nothing and leaves Subtle active");

                // Paced 90 Hz stream: 11.111 ms inter-frame cadence (3.5 ms active render work + 7.611 ms pacing wait).
                // Even though total frame-to-frame interval is 11.111 ms (> 10.22 ms OverBudget threshold),
                // active work is 3.5 ms so headroom MUST stay Optimal and VRS MUST NEVER falsely escalate!
                for (int i = 0; i < 60; ++i)
                {
                    var work = new StereoFrameWork(timingWiring);
                    fakeClockTicks += 3500L; // 3.5 ms active stereo render/submit work
                    work.Submitted();
                    work.Dispose();
                    check(timingWiring.ReadDiagnostics().RecordedFrameSamples == i + 1,
                        "Paced 90 Hz active work sample recorded exactly once at " + i);
                    check(timingWiring.Tick(),
                        "Wiring tick succeeded during paced 90 Hz stream at " + i);
                    fakeClockTicks += 7611L; // 7.611 ms runtime pacing/vsync idle wait (total 11.111 ms = 90 Hz)
                }

                check(srpHost.LastHeadroomState == SrpStereoHeadroomState.Optimal &&
                      srpHost.LastFoveationTier == SrpFoveationTier.Disabled &&
                      timingWiring.Bridge.AppliedTier == SrpFoveationTier.Disabled &&
                      timingVrs.PolicySuspended &&
                      srpHost.FoveationPolicyAdapter.ReadDiagnostics().Escalations == 0,
                    "Paced 90 Hz stream with 3.5 ms active work stays Optimal with zero false escalations");

                // 1,000 steady-state paced 90 Hz Begin/Complete/Tick cycles allocate 0 B
                long beforeSteadyTiming = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i)
                {
                    timingWiring.BeginStereoFrameWork();
                    fakeClockTicks += 3500L;
                    if (!timingWiring.CompleteStereoFrameWork() || !timingWiring.Tick())
                        throw new InvalidOperationException("Steady-state paced timing loop failed at " + i);
                    fakeClockTicks += 7611L;
                }
                long afterSteadyTiming = GC.GetAllocatedBytesForCurrentThread();
                check(afterSteadyTiming == beforeSteadyTiming &&
                      timingWiring.ReadDiagnostics().RecordedFrameSamples == 1060 &&
                      srpHost.LastHeadroomState == SrpStereoHeadroomState.Optimal &&
                      srpHost.FoveationPolicyAdapter.ReadDiagnostics().Escalations == 0,
                    "1,000 steady-state paced 90 Hz Begin/Complete/Tick cycles allocate 0 B and never falsely escalate, got " + (afterSteadyTiming - beforeSteadyTiming));

                // Inject slow active render work (18.0 ms active work -> OverBudget):
                // under Balanced aggressiveness, policy escalates Disabled (0) -> Subtle (1) -> Balanced (2) and VRS observes Preset=2
                for (int i = 0; i < 30; ++i)
                {
                    timingWiring.BeginStereoFrameWork();
                    fakeClockTicks += 18000L; // 18.0 ms active render/submit work
                    check(timingWiring.CompleteStereoFrameWork(),
                        "Slow stereo work sample recorded at " + i);
                    check(timingWiring.Tick(),
                        "Wiring tick succeeded during slow-work escalation at " + i);
                }

                var eyeInput = new D3D12VrsPrepareEyeInput
                {
                    EyeIndex = 0u,
                    RenderWidth = 1920u,
                    RenderHeight = 1920u,
                    UploadCompletionFenceValue = 1UL,
                };
                check(srpHost.LastFoveationTier == SrpFoveationTier.Balanced &&
                      timingWiring.Bridge.AppliedTier == SrpFoveationTier.Balanced &&
                      !timingVrs.PolicySuspended &&
                      timingTransport.ActivePreset == 2u &&
                      timingVrs.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
                      timingTransport.LastPreparedPreset == 2u,
                    "Slow active stereo work drove end-to-end escalation to Balanced (Preset=2) observed by PrepareEye()");

                // Inject fast active render work at paced 90 Hz (4.0 ms active work + 7.111 ms pacing idle -> Optimal):
                // policy relaxes Balanced (2) -> Subtle (1) -> Disabled (0)
                for (int i = 0; i < 40; ++i)
                {
                    timingWiring.BeginStereoFrameWork();
                    fakeClockTicks += 4000L; // 4.0 ms active render/submit work
                    check(timingWiring.CompleteStereoFrameWork(),
                        "Fast stereo work sample recorded at " + i);
                    check(timingWiring.Tick(),
                        "Wiring tick succeeded during fast-work relaxation at " + i);
                    fakeClockTicks += 7111L; // 7.111 ms pacing idle
                }

                var finalDiag = timingWiring.ReadDiagnostics();
                check(srpHost.LastHeadroomState == SrpStereoHeadroomState.Optimal &&
                      srpHost.LastFoveationTier == SrpFoveationTier.Disabled &&
                      timingWiring.Bridge.AppliedTier == SrpFoveationTier.Disabled &&
                      timingVrs.PolicySuspended &&
                      !timingVrs.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
                      finalDiag.RecordedFrameSamples == 1130 &&
                      finalDiag.FormatDiagnostic().Contains("samples=1130"),
                    "Fast active stereo work at paced 90 Hz drove end-to-end relaxation to Disabled (VRS suspended)");
            }

            check(timingVrs.TryShutdown("test_complete"), "Timing regression VRS host shut down cleanly");
        }
    }
}
