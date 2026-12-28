using System;
using System.Threading;
using Ugevr.Il2Cpp;
using Ugevr.Il2CppTests;

namespace Ugevr.Il2CppVrSessionTests
{
    sealed unsafe partial class SessionFixture
    {
        public void RunSuite()
        {
            CheckStereoOnly();
            CheckStartupRollback();
            CheckFullSession();
            CheckDeferredDisposal();
            CheckReentrancy();
            CheckNonOwnerDisposal();
            Console.WriteLine($"Il2CppVrSessionOrchestrator 7-subsystem live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        void CheckStereoOnly()
        {
            // Stereo-only mode: all 6 optional subsystems omitted -> SubsystemUnavailable with 0 B alloc.
            stereoMock.ResetAll(0u);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll))
            {
                Require(!orch.HasCanvasInput && !orch.HasCameraRig && !orch.HasSceneDiscovery &&
                        !orch.HasDepthTexture && !orch.HasAudioListener && !orch.HasTimePhysics,
                    $"{label}: stereo-only optional flags");
                Require(orch.DepthTextureAbiVersion == 0u && orch.AudioListenerAbiVersion == 0u && orch.TimePhysicsAbiVersion == 0u,
                    $"{label}: absent depth/audio/time ABI versions must be 0");

                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoOnly: true);
                Require(orch.Initialize(in initReq, out Il2CppVrSessionInitResult initRes) == Il2CppVrSessionStatus.Ok &&
                        !initRes.HasDepthTexture && !initRes.HasAudioListener && !initRes.HasTimePhysics,
                    $"{label}: stereo-only init failed");

                // Warmup + verify 0 B alloc when optional depth, audio, & time/physics subsystems are absent.
                Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.SubsystemUnavailable,
                    $"{label}: absent depth query must return SubsystemUnavailable");
                Require(orch.DiscoverActiveAudioListener(out _, out _) == Il2CppVrSessionStatus.SubsystemUnavailable,
                    $"{label}: absent audio discover must return SubsystemUnavailable");
                Require(orch.ReadTimeTelemetry(out _, out _) == Il2CppVrSessionStatus.SubsystemUnavailable &&
                        orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.SubsystemUnavailable,
                    $"{label}: absent time calls must return SubsystemUnavailable");
                long unavailAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                Il2CppVrSessionStatus unavailDepth = orch.QueryGlobalDepthTextures(out _, out _);
                Il2CppVrSessionStatus unavailAudio = orch.DiscoverActiveAudioListener(out _, out _);
                Il2CppVrSessionStatus unavailTimeTel = orch.ReadTimeTelemetry(out _, out _);
                Il2CppVrSessionStatus unavailTimeHz = orch.ApplyRefreshRateHz(90.0f, out _);
                long unavailAllocDelta = GC.GetAllocatedBytesForCurrentThread() - unavailAllocBefore;
                Require(unavailDepth == Il2CppVrSessionStatus.SubsystemUnavailable &&
                        unavailAudio == Il2CppVrSessionStatus.SubsystemUnavailable &&
                        unavailTimeTel == Il2CppVrSessionStatus.SubsystemUnavailable &&
                        unavailTimeHz == Il2CppVrSessionStatus.SubsystemUnavailable &&
                        unavailAllocDelta == 0L,
                    $"{label}: absent optional calls allocated {unavailAllocDelta} B");

                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: stereo-only shutdown failed");
            }
        }

        void CheckStartupRollback()
        {
            // Transactional 7th-subsystem startup rollback (TimePhysics stripped -> rolls back all 6 prior subsystems).
            ResetMocks(timeFlags: kTimeStripAll);
            using (var orch = CreateOrchestrator())
            {
                // A failure partway through startup should unwind just the live
                // prefix. The stripped time plugin must not replace the rig error.
                var badRig = MakeInitRequest();
                badRig.CameraRigAbiOverride = (UgevrIl2CppRigAbiMode)99;
                Require(orch.Initialize(in badRig, out var failed) == Il2CppVrSessionStatus.InvalidValue &&
                        failed.CameraRigStatus == UgevrIl2CppRigStatus.InvalidValue &&
                        failed.TimePhysicsStatus == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: startup lost the first subsystem failure");
                Require(orch.ReadDiagnostics(out var rolledBack) == Il2CppVrSessionStatus.Ok &&
                        !rolledBack.Initialized && !rolledBack.Draining && !rolledBack.StereoActive &&
                        !rolledBack.CanvasInputActive && !rolledBack.CameraRigActive,
                    $"{label}: partial startup left active subsystems");

                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Il2CppVrSessionStatus initSt = orch.Initialize(in initReq, out Il2CppVrSessionInitResult initRes);
                Require(initSt == Il2CppVrSessionStatus.SubsystemFailed &&
                        initRes.StereoStatus == UgevrIl2CppAbiStatus.Ok &&
                        initRes.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        initRes.CameraRigStatus == UgevrIl2CppRigStatus.Ok &&
                        initRes.SceneDiscoveryStatus == UgevrIl2CppSceneStatus.Ok &&
                        initRes.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok &&
                        initRes.AudioListenerStatus == UgevrIl2CppAudioStatus.Ok &&
                        initRes.TimePhysicsStatus == UgevrIl2CppTimeStatus.MissingCapabilities,
                    $"{label}: 7th-subsystem rollback statuses mismatch");
                Require(orch.ReadDiagnostics(out Il2CppVrSessionDiagnostics diag) == Il2CppVrSessionStatus.Ok && !diag.Initialized,
                    $"{label}: orchestrator must stay uninitialized after 7th-subsystem rollback");

                // Unstrip time/physics and re-initialize cleanly on the same orchestrator.
                timeMock.ResetState(0u);
                Require(orch.Initialize(in initReq, out initRes) == Il2CppVrSessionStatus.Ok &&
                        initRes.HasDepthTexture && initRes.HasAudioListener && initRes.HasTimePhysics,
                    $"{label}: re-init after 7th-subsystem rollback failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after re-init failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u &&
                    depthMock.ActiveGcHandles() == 0u && audioMock.ActiveGcHandles() == 0u,
                $"{label}: 7th-subsystem rollback leaked handles");
        }

        void CheckFullSession()
        {
            // Full 7-subsystem VR+UI+6DOF+SceneDiscovery+DepthTexture+AudioListener+TimePhysics operation +
            //    automatic scene transition with time-restore partial failure recovery + 1,000-frame 0 B steady-state allocs!
            ResetMocks();
            using (var orch = CreateOrchestrator())
            {
                Require(orch.HasDepthTexture && orch.HasAudioListener && orch.HasTimePhysics &&
                        orch.DepthTextureAbiVersion == Il2CppDepthTextureClient.ExpectedAbiVersion &&
                        orch.AudioListenerAbiVersion == Il2CppAudioListenerClient.ExpectedAbiVersion &&
                        orch.TimePhysicsAbiVersion == Il2CppTimeAndPhysicsClient.ExpectedAbiVersion,
                    $"{label}: depth/audio/time ABI mismatch");
                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: full 7-subsys init failed");

                IntPtr hud = ciMock.OverlayHud();
                IntPtr uiCam = ciMock.UiCam();
                IntPtr rigRoot = rigMock.RigRoot();
                IntPtr depthMainCam = depthMock.GetMainCamera();
                IntPtr audioListenerObj = audioMock.GetActiveListener();

                // Configure canvas + rig + depth + audio listener sync + VR 90 Hz fixedDeltaTime.
                Require(orch.AdaptOverlayCanvas(hud, uiCam, 1.75f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: adapt failed");
                UgevrIl2CppRigPoseNative vrRootPose = MakePose(1.5f, 1.7f, -0.4f, 0.0f, 0.70710678f, 0.0f, 0.70710678f);
                Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: write rig failed");
                Require(orch.ConfigureDepthTextureMode(
                        depthMainCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors, false, out _)
                        == Il2CppVrSessionStatus.Ok,
                    $"{label}: configure depth mode failed");
                Require(orch.ReadDepthTextureMode(depthMainCam, out uint depthMode, out _) == Il2CppVrSessionStatus.Ok && depthMode == 5u,
                    $"{label}: depth mode readback mismatch");
                Require(orch.QueryGlobalDepthTextures(out UgevrIl2CppDepthGlobalSnapshotNative gSnap, out _) == Il2CppVrSessionStatus.Ok &&
                        gSnap.DepthTexture.Available == 1 && gSnap.MotionVectorsTexture.Available == 1 &&
                        gSnap.DepthTexture.NativeGpuTexturePtr == new IntPtr(unchecked((long)0xDEADBEEF0001ul)) &&
                        gSnap.MotionVectorsTexture.NativeGpuTexturePtr == new IntPtr(unchecked((long)0xDEADBEEF0002ul)),
                    $"{label}: global depth/motion query mismatch");

                UgevrIl2CppAudioPoseNative hmdAudioPose = MakeAudioPose(4.5f, 1.7f, -2.25f, 0.0f, 0.70710678f, 0.0f, 0.70710678f);
                Require(orch.DiscoverActiveAudioListener(out UgevrIl2CppAudioListenerInfoNative aInfo, out _) == Il2CppVrSessionStatus.Ok &&
                        aInfo.Found == 1 && aInfo.ListenerObject == audioListenerObj,
                    $"{label}: DiscoverActiveAudioListener failed");
                Require(orch.SyncActiveAudioListenerPose(in hmdAudioPose, out aInfo, out _) == Il2CppVrSessionStatus.Ok &&
                        aInfo.Found == 1 && Near(aInfo.WorldPose.PosX, 4.5f),
                    $"{label}: SyncActiveAudioListenerPose failed");
                Require(orch.ReadAudioListenerPose(audioListenerObj, out UgevrIl2CppAudioPoseNative readAudio, out _) == Il2CppVrSessionStatus.Ok &&
                        Near(readAudio.PosX, 4.5f),
                    $"{label}: ReadAudioListenerPose mismatch");

                Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok &&
                        Near(timeMock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
                    $"{label}: ApplyRefreshRateHz(90) failed");
                Require(orch.ReadTimeTelemetry(out UgevrIl2CppTimeTelemetryNative timeTel, out _) == Il2CppVrSessionStatus.Ok &&
                        timeTel.HasFixedDeltaTime == 1 && Near(timeTel.FixedDeltaTime, 1.0f / 90.0f),
                    $"{label}: ReadTimeTelemetry mismatch");

                // Baseline scene poll must NOT spuriously restore canvas, rig, depth, audio listener, or fixedDeltaTime.
                Require(orch.PollSceneAndTransition(out Il2CppVrScenePollResult p0) == Il2CppVrSessionStatus.Ok &&
                        p0.IsBaselinePoll && !p0.TransitionTriggered, $"{label}: baseline poll mismatch");
                Require(orch.ReadDepthTextureMode(depthMainCam, out depthMode, out _) == Il2CppVrSessionStatus.Ok && depthMode == 5u,
                    $"{label}: baseline poll must not restore depth camera");
                Require(orch.ReadAudioListenerPose(audioListenerObj, out readAudio, out _) == Il2CppVrSessionStatus.Ok && Near(readAudio.PosX, 4.5f),
                    $"{label}: baseline poll must not restore audio listener");
                Require(Near(timeMock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
                    $"{label}: baseline poll must not restore fixedDeltaTime");

                // Single-scene transition -> auto-restores canvas, rig, depth, audio listener, AND exact 0.02f fixedDeltaTime!
                sceneMock.LoadSingleScene(200, "Level01", "Assets/Scenes/Level01.unity", 42);
                Require(orch.PollSceneAndTransition(out Il2CppVrScenePollResult p1) == Il2CppVrSessionStatus.Ok &&
                        p1.TransitionTriggered && p1.TransitionResult.Status == Il2CppVrSessionStatus.Ok &&
                        p1.TransitionResult.CanvasRestoreSummary.RestoredCount == 1u &&
                        p1.TransitionResult.RigRestoreSummary.RestoredCount == 1u &&
                        p1.TransitionResult.DepthTextureAttempted &&
                        p1.TransitionResult.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok &&
                        p1.TransitionResult.DepthRestoreSummary.RestoredCount == 1u &&
                        p1.TransitionResult.AudioListenerAttempted &&
                        p1.TransitionResult.AudioListenerStatus == UgevrIl2CppAudioStatus.Ok &&
                        p1.TransitionResult.AudioRestoreSummary.RestoredCount == 1u &&
                        p1.TransitionResult.TimePhysicsAttempted &&
                        p1.TransitionResult.TimePhysicsStatus == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: auto scene-transition 7-subsystem restore failed");
                Require(orch.ReadDepthTextureMode(depthMainCam, out depthMode, out _) == Il2CppVrSessionStatus.Ok && depthMode == 0u,
                    $"{label}: depth camera not auto-restored to None");
                Require(orch.ReadAudioListenerPose(audioListenerObj, out readAudio, out _) == Il2CppVrSessionStatus.Ok &&
                        Near(readAudio.PosX, 1.0f) && Near(readAudio.PosY, 2.0f) && Near(readAudio.PosZ, 3.0f),
                    $"{label}: audio listener not auto-restored to original pose");
                Require(timeMock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: fixedDeltaTime not auto-restored to exact 0.02f");

                // Re-configure canvas + rig + depth + audio + time, reject ONLY time restore (nearby rounding 0.02005f),
                // trigger additive scene transition -> PollSceneAndTransition surfaces PartialFailure while canvas, rig,
                // depth, & audio STILL restore and time/physics keeps baseline custody for exact retry!
                Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: re-adapt failed");
                Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: re-write rig failed");
                Require(orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: re-configure depth failed");
                Require(orch.SyncActiveAudioListenerPose(in hmdAudioPose, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: re-sync audio failed");
                Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: re-apply 90 Hz failed");
                timeMock.SetFlags(kTimeRoundRestoreNearby);
                sceneMock.SetAdditiveScene(1, 201, "LightingChunk", "Assets/Scenes/LightingChunk.unity", 7);

                Il2CppVrSessionStatus partialSt = orch.PollSceneAndTransition(out Il2CppVrScenePollResult p2);
                Require(partialSt == Il2CppVrSessionStatus.PartialFailure &&
                        p2.TransitionTriggered &&
                        p2.TransitionResult.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        p2.TransitionResult.CameraRigStatus == UgevrIl2CppRigStatus.Ok &&
                        p2.TransitionResult.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok &&
                        p2.TransitionResult.AudioListenerStatus == UgevrIl2CppAudioStatus.Ok &&
                        p2.TransitionResult.TimePhysicsAttempted &&
                        p2.TransitionResult.TimePhysicsStatus == UgevrIl2CppTimeStatus.WriteVerificationFailed,
                    $"{label}: time partial-failure scene transition mismatch");

                // Unblock time restore and recover exact 0.02f via RestoreFixedDeltaTime()!
                timeMock.SetFlags(0u);
                Require(orch.RestoreFixedDeltaTime(out _) == Il2CppVrSessionStatus.Ok &&
                        timeMock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: RestoreFixedDeltaTime recovery failed");

                // Wrong-thread enforcement on depth, audio, & time methods + concurrent 7-subsystem ReadDiagnostics.
                Il2CppVrSessionStatus wtDepthQuery = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtAudioSync = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtTimeApply = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus bgDiagSt = Il2CppVrSessionStatus.Busy;
                Il2CppVrSessionDiagnostics bgDiag = default;
                var bg = new Thread(() =>
                {
                    wtDepthQuery = orch.QueryGlobalDepthTextures(out _, out _);
                    wtAudioSync = orch.SyncActiveAudioListenerPose(in hmdAudioPose, out _);
                    wtTimeApply = orch.ApplyRefreshRateHz(120.0f, out _);
                    bgDiagSt = orch.ReadDiagnostics(out bgDiag);
                });
                bg.Start();
                bg.Join();
                Require(wtDepthQuery == Il2CppVrSessionStatus.WrongThread &&
                        wtAudioSync == Il2CppVrSessionStatus.WrongThread &&
                        wtTimeApply == Il2CppVrSessionStatus.WrongThread,
                    $"{label}: wrong-thread depth/audio/time refusal failed");
                Require(bgDiagSt == Il2CppVrSessionStatus.Ok && bgDiag.Initialized &&
                        bgDiag.HasStereoDiagnostics && bgDiag.HasCanvasInputDiagnostics &&
                        bgDiag.HasCameraRigDiagnostics && bgDiag.HasSceneDiscoveryDiagnostics &&
                        bgDiag.HasDepthTextureDiagnostics && bgDiag.HasAudioListenerDiagnostics &&
                        bgDiag.HasTimePhysicsDiagnostics &&
                        bgDiag.DepthTextureActive && bgDiag.AudioListenerActive && bgDiag.TimePhysicsActive &&
                        bgDiag.DepthTextureDiagnostics.DepthPropertyId == 401 &&
                        bgDiag.AudioListenerDiagnostics.SupportsDiscovery == 1 &&
                        bgDiag.TimePhysicsDiagnostics.SupportsReversibleFixedDeltaTime == 1,
                    $"{label}: concurrent 7-subsystem ReadDiagnostics mismatch");

                // 1,000-frame 0 B steady-state managed allocation probe across ALL 7 subsystems!
                const string axisHoriz = "Horizontal";
                Il2CppStereoSessionFrameRequest frameReq = StereoMockDll.MakeFrameRequest(1280, 720);
                Require(orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: pre-loop depth config failed");
                for (int w = 0; w < 5; w++)
                {
                    Require(orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup scene");
                    Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup depth");
                    Require(orch.SyncActiveAudioListenerPose(in hmdAudioPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup audio");
                    Require(orch.ReadTimeTelemetry(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup time tel");
                    Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup time hz");
                    Require(orch.ReadWorldPose(rigRoot, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup read");
                    Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup write");
                    Require(orch.GetAxisRaw(axisHoriz, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup axis");
                    Require(orch.GetKeyInt(32, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup key");
                    Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult wr) == Il2CppVrSessionStatus.Ok,
                        $"{label}: warmup render");
                    Require(orch.RetireFrameLease(wr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup retire");
                    Require(orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup diag");
                }

                uint sceneNamesBefore = sceneMock.NameQueryCalls();
                uint depthStringsBefore = depthMock.StringNewCalls();
                uint depthPropBefore = depthMock.PropertyToIdCalls();
                uint audioScansBefore = audioMock.FindObjectsCalls();
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (orch.PollSceneAndTransition(out Il2CppVrScenePollResult sp) != Il2CppVrSessionStatus.Ok || sp.TransitionTriggered)
                        throw new InvalidOperationException($"{label}: 1000-frame PollSceneAndTransition failed at {i}");
                    if (orch.QueryGlobalDepthTextures(out UgevrIl2CppDepthGlobalSnapshotNative ds, out _) != Il2CppVrSessionStatus.Ok ||
                        ds.DepthTexture.Available != 1 || ds.MotionVectorsTexture.Available != 1)
                        throw new InvalidOperationException($"{label}: 1000-frame QueryGlobalDepthTextures failed at {i}");
                    if (orch.SyncActiveAudioListenerPose(in hmdAudioPose, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame SyncActiveAudioListenerPose failed at {i}");
                    if (orch.ReadTimeTelemetry(out UgevrIl2CppTimeTelemetryNative tt, out _) != Il2CppVrSessionStatus.Ok ||
                        tt.HasFixedDeltaTime != 1)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadTimeTelemetry failed at {i}");
                    if (orch.ApplyRefreshRateHz((i & 1) == 0 ? 90.0f : 120.0f, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ApplyRefreshRateHz failed at {i}");
                    if (orch.ReadWorldPose(rigRoot, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadWorldPose failed at {i}");
                    if (orch.WriteWorldPose(rigRoot, in vrRootPose, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame WriteWorldPose failed at {i}");
                    if (orch.GetAxisRaw(axisHoriz, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetAxisRaw failed at {i}");
                    if (orch.GetKeyInt(32, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetKeyInt failed at {i}");
                    if (orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame RenderStereoFrame failed at {i}");
                    if (orch.RetireFrameLease(fr.LeaseToken, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame RetireFrameLease failed at {i}");
                    if (orch.ReadDiagnostics(out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadDiagnostics failed at {i}");
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: expected 0 B across 1,000 full 7-subsystem frames, got {allocDelta} B");
                Require(sceneMock.NameQueryCalls() == sceneNamesBefore &&
                        depthMock.StringNewCalls() == depthStringsBefore &&
                        depthMock.PropertyToIdCalls() == depthPropBefore &&
                        audioMock.FindObjectsCalls() == audioScansBefore,
                    $"{label}: steady-state invoked name/string/PropertyToID/FindObjectsOfType icalls");

                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && shutRes.HasDepthTexture && shutRes.HasAudioListener &&
                        shutRes.HasTimePhysics &&
                        shutRes.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok &&
                        shutRes.AudioListenerStatus == UgevrIl2CppAudioStatus.Ok &&
                        shutRes.TimePhysicsStatus == UgevrIl2CppTimeStatus.Ok &&
                        timeMock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: full 7-subsystem shutdown failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u &&
                    depthMock.ActiveGcHandles() == 0u && audioMock.ActiveGcHandles() == 0u,
                $"{label}: full 7-subsystem suite leaked handles");
        }

        void CheckDeferredDisposal()
        {
            // 7-subsystem deferred Dispose() recovery with active GPU lease + 5 rejected restores
            //    (canvas + rig + depth + audio + time/physics)!
            ResetMocks();
            {
                var orch = CreateOrchestrator();
                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: deferred dispose init failed");

                IntPtr hud = ciMock.OverlayHud();
                IntPtr uiCam = ciMock.UiCam();
                IntPtr rigRoot = rigMock.RigRoot();
                IntPtr depthMainCam = depthMock.GetMainCamera();
                Il2CppStereoSessionFrameRequest frameReq = StereoMockDll.MakeFrameRequest(1280, 720);
                UgevrIl2CppRigPoseNative vrPose = MakePose(2.0f, 1.5f, 0.5f, 0.0f, 0.0f, 0.0f, 1.0f);
                UgevrIl2CppAudioPoseNative audioPose = MakeAudioPose(3.0f, 1.6f, -1.0f, 0.0f, 0.0f, 0.0f, 1.0f);

                Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: adapt failed");
                Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: write pose failed");
                Require(orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: depth config failed");
                Require(orch.SyncActiveAudioListenerPose(in audioPose, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: audio sync failed");
                Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: time apply failed");
                Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) == Il2CppVrSessionStatus.Ok,
                    $"{label}: render failed");
                ulong liveLease = fr.LeaseToken;

                ciMock.SetFlags(kCanvasRejectRestoreRenderMode);
                rigMock.SetFlags(kRigRejectRestoreWrite);
                depthMock.SetFlags(kDepthRejectRestoreWriteOnly);
                audioMock.SetFlags(kAudioRejectRestoreWriteOnly);
                timeMock.SetFlags(kTimeRoundRestoreNearby);
                orch.Dispose();

                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: 7-subsystem Dispose must defer while lease + 5 restores are blocked");
                Require(orch.ReadDiagnostics(out Il2CppVrSessionDiagnostics d) == Il2CppVrSessionStatus.Ok &&
                        !d.SceneDiscoveryActive && d.StereoActive && d.CanvasInputActive &&
                        d.CameraRigActive && d.DepthTextureActive && d.AudioListenerActive && d.TimePhysicsActive,
                    $"{label}: expected SceneDiscovery shut down while 6 others retain custody");
                Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.ShuttingDown &&
                        orch.SyncActiveAudioListenerPose(in audioPose, out _) == Il2CppVrSessionStatus.ShuttingDown &&
                        orch.ApplyRefreshRateHz(120.0f, out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: depth/audio/time calls must reject with ShuttingDown during deferred Dispose");
                Require(orch.ReadTimeTelemetry(out UgevrIl2CppTimeTelemetryNative drainTel, out _) == Il2CppVrSessionStatus.Ok &&
                        drainTel.FixedDeltaTime == 0.02005f,
                    $"{label}: ReadTimeTelemetry must remain callable during deferred Dispose");

                // Unblock all 5 restores + retire lease on the SAME orchestrator, then complete Shutdown().
                ciMock.SetFlags(0u);
                rigMock.SetFlags(0u);
                depthMock.SetFlags(0u);
                audioMock.SetFlags(0u);
                timeMock.SetFlags(0u);
                Require(orch.RetireFrameLease(liveLease, out _) == Il2CppVrSessionStatus.Ok, $"{label}: retire failed");
                Require(orch.RestoreAllCanvases(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: restore canvases failed");
                Require(orch.RestoreAllMounts(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: restore mounts failed");
                Require(orch.RestoreAllDepthCameras(out UgevrIl2CppDepthRestoreSummaryNative dSum, out _) == Il2CppVrSessionStatus.Ok &&
                        dSum.RestoredCount == 1u, $"{label}: RestoreAllDepthCameras while draining failed");
                Require(orch.RestoreAllAudioListeners(out UgevrIl2CppAudioRestoreSummaryNative aSum, out _) == Il2CppVrSessionStatus.Ok &&
                        aSum.RestoredCount == 1u, $"{label}: RestoreAllAudioListeners while draining failed");
                Require(orch.RestoreFixedDeltaTime(out _) == Il2CppVrSessionStatus.Ok &&
                        timeMock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: RestoreFixedDeltaTime while draining failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: final 7-subsystem shutdown failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose,
                    $"{label}: all 7 native DLLs must be cleanly unloaded");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u &&
                    depthMock.ActiveGcHandles() == 0u && audioMock.ActiveGcHandles() == 0u,
                $"{label}: 7-subsystem deferred dispose leaked handles");
        }

        void CheckReentrancy()
        {
            // Reentrant callback Busy + callback-time Dispose() from Stereo, Depth, Audio, AND TimePhysics callbacks.
            ResetMocks(stereoFlags: kStereoStripCameraRenderOnly);
            {
                StereoFallbackTableNative fb = default;
                fb.Size = (uint)sizeof(StereoFallbackTableNative);
                delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> cbPtr = &FallbackCameraRenderCallback;
                fb.CameraRender = (IntPtr)cbPtr;

                var orch = CreateOrchestrator();
                Il2CppVrSessionInitRequest initReq = MakeInitRequest((IntPtr)(&fb));
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: stereo cb init failed");

                s_activeCallbackOrch = orch;
                s_callbackRigMount = rigMock.LeftHand();
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;

                Il2CppStereoSessionFrameRequest frameReq = StereoMockDll.MakeFrameRequest(1280, 720);
                Il2CppVrSessionStatus renderSt = orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy && renderSt != Il2CppVrSessionStatus.Ok && fr.RequiresLeaseRetirement,
                    $"{label}: stereo callback Busy + retained lease failed");
                Require(orch.RetireFrameLease(fr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: retire failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after stereo cb failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose, $"{label}: stereo cb dispose incomplete");
            }

            ResetMocks();
            {
                var orch = CreateOrchestrator();
                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: depth cb init failed");

                s_activeCallbackOrch = orch;
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;
                delegate* unmanaged[Cdecl]<void> depthHookPtr = &DepthReentrancyCallback;
                depthMock.SetReentrancyHook((IntPtr)depthHookPtr);

                Require(orch.ReadDepthTextureMode(depthMock.GetMainCamera(), out _, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: depth callback read failed");
                depthMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy, $"{label}: depth callback Busy reentrancy failed");
                Require(orch.IsDisposePending && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: depth callback Dispose must defer cleanly");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after depth callback Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose, $"{label}: depth callback Dispose incomplete");
            }

            ResetMocks();
            {
                var orch = CreateOrchestrator();
                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: audio cb init failed");

                s_activeCallbackOrch = orch;
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;
                delegate* unmanaged[Cdecl]<void> audioHookPtr = &AudioReentrancyCallback;
                audioMock.SetReentrancyHook((IntPtr)audioHookPtr);

                Require(orch.ReadAudioListenerPose(audioMock.GetActiveListener(), out _, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: audio callback read failed");
                audioMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy, $"{label}: audio callback Busy reentrancy failed");
                Require(orch.IsDisposePending && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: audio callback Dispose must defer cleanly");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after audio callback Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose, $"{label}: audio callback Dispose incomplete");
            }

            ResetMocks();
            {
                var orch = CreateOrchestrator();
                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: time cb init failed");
                Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: time cb apply failed");

                s_activeCallbackOrch = orch;
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;
                delegate* unmanaged[Cdecl]<void> timeHookPtr = &TimeReentrancyCallback;
                timeMock.SetReentrancyHook((IntPtr)timeHookPtr);

                Require(orch.ReadTimeTelemetry(out _, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: time callback read failed");
                timeMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy, $"{label}: time callback Busy reentrancy failed");
                Require(orch.IsDisposePending && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: time callback Dispose must defer cleanly");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown &&
                        timeMock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: shutdown after time callback Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose, $"{label}: time callback Dispose incomplete");
            }
        }

        void CheckNonOwnerDisposal()
        {
            // Non-owner Dispose() custody + DI constructor ownership across all 7 subsystems.
            ResetMocks();
            {
                var stereoClient = new Il2CppStereoRuntimeClient(stereoDll) { OnDiagnosticsAdmittedForTest = null };
                var ciClient = new Il2CppCanvasInputClient(canvasInputDll) { OnDiagnosticsAdmittedForTest = null };
                var rigClient = new Il2CppCameraRigClient(cameraRigDll) { OnDiagnosticsAdmittedForTest = null };
                var sceneClient = new Il2CppSceneDiscoveryClient(sceneDiscoveryDll) { OnDiagnosticsAdmittedForTest = null };
                var depthClient = new Il2CppDepthTextureClient(depthTextureDll) { OnDiagnosticsAdmittedForTest = null };
                var audioClient = new Il2CppAudioListenerClient(audioListenerDll) { OnDiagnosticsAdmittedForTest = null };
                var timeClient = new Il2CppTimeAndPhysicsClient(timePhysicsDll) { OnDiagnosticsAdmittedForTest = null };
                var stereoAdapter = new Il2CppStereoSessionAdapter(stereoClient, ownsClient: true);
                var ciAdapter = new Il2CppCanvasInputSessionAdapter(ciClient, ownsClient: true);
                var rigAdapter = new Il2CppCameraRigSessionAdapter(rigClient, ownsClient: true);
                var orch = new Il2CppVrSessionOrchestrator(
                    stereoAdapter, ciAdapter, rigAdapter,
                    ownsAdapters: true,
                    sceneDiscoveryClient: sceneClient,
                    depthTextureClient: depthClient,
                    audioListenerClient: audioClient,
                    timePhysicsClient: timeClient);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest();
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: DI 7-subsys init failed");

                var bgDispose = new Thread(() => orch.Dispose());
                bgDispose.Start();
                bgDispose.Join();

                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: non-owner Dispose must defer cleanly across all 7 subsystems");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: owner Shutdown after non-owner Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose &&
                        stereoAdapter.IsDisposed && ciAdapter.IsDisposed && rigAdapter.IsDisposed &&
                        sceneClient.IsDisposed && depthClient.IsDisposed && audioClient.IsDisposed && timeClient.IsDisposed,
                    $"{label}: non-owner Dispose must finalize cleanly and dispose all 7 owned subsystems");
            }
        }
    }
}
