using System.Collections.Generic;
using System;
using System.IO;
using System.Threading;
using Ugevr.Il2Cpp;
using Ugevr.Il2CppTests;

namespace Ugevr.Il2CppVrSessionTests
{
    sealed unsafe partial class SessionFixture
    {
        void CopyPlugins(string directory, bool includeTime = true)
        {
            File.Copy(stereoDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.StereoDllFileName));
            File.Copy(canvasInputDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.CanvasInputDllFileName));
            File.Copy(cameraRigDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.CameraRigDllFileName));
            File.Copy(sceneDiscoveryDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.SceneDiscoveryDllFileName));
            File.Copy(depthTextureDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.DepthTextureDllFileName));
            File.Copy(audioListenerDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.AudioListenerDllFileName));
            if (includeTime) File.Copy(timePhysicsDll, Path.Combine(directory, Il2CppVrRuntimeBootstrap.TimePhysicsDllFileName));
        }

        static Il2CppVrBootstrapOptions AllModules(string directory) => new()
        {
            PluginDirectory = directory,
            EnableStereo = true,
            EnableCanvasInput = true,
            EnableCameraRig = true,
            EnableSceneDiscovery = true,
            EnableDepthTexture = true,
            EnableAudioListener = true,
            EnableTimePhysics = true,
        };

        // Round-trip the controller's exact verified set through the player's
        // environment parser, including inherited flags from a prior launch.
        void CheckModuleSelection(string directory)
        {
            var env = new Dictionary<string, string>();
            var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in Il2CppVrRuntimeBootstrap.AllEnvironmentVariables) env[key] = "1";
            void Check(Il2CppVrSubsystemMask expected)
            {
                Il2CppModules.Configure(env, verified);
                foreach (string key in Il2CppVrRuntimeBootstrap.AllEnvironmentVariables)
                    Environment.SetEnvironmentVariable(key, env.GetValueOrDefault(key));
                var options = Il2CppVrBootstrapOptions.FromEnvironment(directory);
                bool active = expected != Il2CppVrSubsystemMask.None;
                Require(options.GetEnabledMask() == expected && options.AutoDetachOpenVr == active &&
                    options.HookProcessExit == active && options.RefuseIfShippedOpenXrLoaded == active,
                    $"{label}: verified subsystem selection {expected}");
            }
            verified.Add(Path.GetFileName(audioListenerDll));
            Check(Il2CppVrSubsystemMask.None);
            verified.Add(Path.GetFileName(stereoDll));
            Check(Il2CppVrSubsystemMask.Stereo | Il2CppVrSubsystemMask.AudioListener);
            verified.Clear();
            foreach (var module in Il2CppModules.Modules) verified.Add(module.File);
            Check(Il2CppVrSubsystemMask.All);
            foreach (var flag in Il2CppModules.SessionFlags) Environment.SetEnvironmentVariable(flag, null);
        }

        public void RunBootstrapSuite()
        {
            string pluginDir = Path.GetDirectoryName(stereoDll);
            var initReq = MakeInitRequest();
            var keys = Il2CppVrRuntimeBootstrap.AllEnvironmentVariables;
            var saved = Array.ConvertAll(keys, Environment.GetEnvironmentVariable);
            try
            {
                CheckDisabledStartup(pluginDir, in initReq);
                CheckMissingAndCorruptPlugin(pluginDir, in initReq);
                CheckStartupFailureUnloadsPlugins(pluginDir, in initReq);

                CheckModuleSelection(pluginDir);
                CheckBootstrapFrames(pluginDir, in initReq);
                CheckBootstrapDeferredDisposal(pluginDir, in initReq);
                CheckBootstrapNonOwnerDisposal(pluginDir, in initReq);
                CheckShutdownCallbackDisposal(pluginDir, in initReq);
                CheckStartupCallbackDisposal(pluginDir, in initReq);
                CheckBootstrapPreflightAndRuntimeDetach(pluginDir, in initReq);
            }
            finally
            {
                for (int i = 0; i < keys.Length; ++i)
                    Environment.SetEnvironmentVariable(keys[i], saved[i]);
            }

            Console.WriteLine($"Il2CppVrRuntimeBootstrap 7-DLL live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        void CheckDisabledStartup(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableStereo, null);
            Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCanvasInput, "1");
            Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableAudioListener, "1");
            Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableTimePhysics, "1");

            using (var boot = new Il2CppVrRuntimeBootstrap())
            {
                // Warmup JIT first.
                Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out Il2CppVrBootstrapStartResult wRes) == Il2CppVrBootstrapStatus.Disabled &&
                        wRes.Status == Il2CppVrBootstrapStatus.Disabled && boot.Orchestrator == null,
                    $"{label}: disabled env warmup failed");
                Il2CppVrBootstrapOptions disabledOpts = default;
                disabledOpts.PluginDirectory = pluginDir;
                Require(boot.TryStart(in disabledOpts, in initReq, out _) == Il2CppVrBootstrapStatus.Disabled,
                    $"{label}: disabled options warmup failed");

                long allocBeforeEnv = GC.GetAllocatedBytesForCurrentThread();
                Il2CppVrBootstrapStatus envSt = boot.TryStartFromEnvironment(pluginDir, in initReq, out _);
                long allocDeltaEnv = GC.GetAllocatedBytesForCurrentThread() - allocBeforeEnv;
                Require(envSt == Il2CppVrBootstrapStatus.Disabled && allocDeltaEnv == 0L,
                    $"{label}: disabled TryStartFromEnvironment allocated {allocDeltaEnv} B");

                long allocBeforeOpts = GC.GetAllocatedBytesForCurrentThread();
                Il2CppVrBootstrapStatus optsSt = boot.TryStart(in disabledOpts, in initReq, out _);
                long allocDeltaOpts = GC.GetAllocatedBytesForCurrentThread() - allocBeforeOpts;
                Require(optsSt == Il2CppVrBootstrapStatus.Disabled && allocDeltaOpts == 0L,
                    $"{label}: disabled TryStart allocated {allocDeltaOpts} B");
            }
        }

        void CheckMissingAndCorruptPlugin(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            string tempDir = Path.Combine(pluginDir, "boot-rollback-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                CopyPlugins(tempDir, includeTime: false);
                // Check the whole plugin set before loading the first DLL.
                var missingOpts = AllModules(tempDir);
                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    Require(boot.Preflight(in missingOpts, initReq.StereoGameAssemblyModule, out var pre) == Il2CppVrBootstrapStatus.MissingNativeDll &&
                            boot.TryStart(in missingOpts, in initReq, out var res) == pre.Status &&
                            res.FailedSubsystem == pre.MissingSubsystemDll && res.EnabledSubsystems == pre.RequestedSubsystems &&
                            res.FailedSubsystem == Il2CppVrSubsystemMask.TimePhysics &&
                            !boot.IsStarted && boot.Orchestrator == null,
                        $"{label}: missing 7th DLL must fail closed with MissingNativeDll");
                }

                // Failure to load the last DLL must release the first six.
                File.WriteAllBytes(Path.Combine(tempDir, Il2CppVrRuntimeBootstrap.TimePhysicsDllFileName), new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    Require(boot.TryStart(in missingOpts, in initReq, out Il2CppVrBootstrapStartResult res) == Il2CppVrBootstrapStatus.DllLoadFailed &&
                            !boot.IsStarted && boot.Orchestrator == null && !boot.RetainedNativeLibraryOnDispose,
                        $"{label}: corrupt 7th DLL must fail closed with DllLoadFailed and 0 leaked handles");
                }
            }
            finally
            {
                // Windows refuses to delete a loaded DLL.
                Directory.Delete(tempDir, recursive: true);
            }
        }

        void CheckStartupFailureUnloadsPlugins(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            ResetMocks(timeFlags: kTimeStripAll);
            string tempInitDir = Path.Combine(pluginDir, "boot-init-rollback-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempInitDir);
            try
            {
                CopyPlugins(tempInitDir);

                var all7Opts = AllModules(tempInitDir);
                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    Require(boot.TryStart(in all7Opts, in initReq, out Il2CppVrBootstrapStartResult res) == Il2CppVrBootstrapStatus.InitializeFailed &&
                            res.FailedSubsystem == Il2CppVrSubsystemMask.TimePhysics &&
                            res.HasInitResult && !boot.IsStarted && boot.Orchestrator == null &&
                            !boot.RetainedNativeLibraryOnDispose,
                        $"{label}: init rollback must unload all 7 native libraries cleanly");
                }
            }
            finally
            {
                // Deleting the directory verifies that initialization failure released every DLL.
                Directory.Delete(tempInitDir, recursive: true);
            }
        }

        void CheckBootstrapFrames(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            ResetMocks();

            using (var boot = new Il2CppVrRuntimeBootstrap())
            {
                Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out Il2CppVrBootstrapStartResult startRes) == Il2CppVrBootstrapStatus.Ok &&
                        startRes.EnabledSubsystems == Il2CppVrSubsystemMask.All &&
                        boot.IsStarted && boot.Orchestrator != null &&
                        boot.Orchestrator.HasAudioListener && boot.Orchestrator.HasTimePhysics,
                    $"{label}: full 7-DLL env startup failed");

                Il2CppVrSessionOrchestrator orch = boot.Orchestrator;
                IntPtr rigRoot = rigMock.RigRoot();
                IntPtr depthCam = depthMock.GetMainCamera();
                UgevrIl2CppRigPoseNative vrPose = MakePose(1.0f, 1.7f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                UgevrIl2CppAudioPoseNative audioPose = MakeAudioPose(1.0f, 1.7f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Il2CppStereoSessionFrameRequest frameReq = StereoMockDll.MakeFrameRequest(1280, 720);

                Require(orch.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: bootstrap depth config failed");
                Require(orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Ok, $"{label}: bootstrap baseline scene poll failed");

                for (int w = 0; w < 5; w++)
                {
                    Require(orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup scene");
                    Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup depth");
                    Require(orch.SyncActiveAudioListenerPose(in audioPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup audio");
                    Require(orch.ReadTimeTelemetry(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup time tel");
                    Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup time hz");
                    Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup rig");
                    Require(orch.GetAxisRaw("Horizontal", out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup input");
                    Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult wr) == Il2CppVrSessionStatus.Ok,
                        $"{label}: boot warmup stereo");
                    Require(orch.RetireFrameLease(wr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup retire");
                    Require(boot.ReadDiagnostics(out _) == Il2CppVrBootstrapStatus.Ok, $"{label}: boot warmup diag");
                }

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (orch.PollSceneAndTransition(out _) != Il2CppVrSessionStatus.Ok ||
                        orch.QueryGlobalDepthTextures(out _, out _) != Il2CppVrSessionStatus.Ok ||
                        orch.SyncActiveAudioListenerPose(in audioPose, out _) != Il2CppVrSessionStatus.Ok ||
                        orch.ReadTimeTelemetry(out _, out _) != Il2CppVrSessionStatus.Ok ||
                        orch.ApplyRefreshRateHz((i & 1) == 0 ? 90.0f : 120.0f, out _) != Il2CppVrSessionStatus.Ok ||
                        orch.WriteWorldPose(rigRoot, in vrPose, out _) != Il2CppVrSessionStatus.Ok ||
                        orch.GetAxisRaw("Horizontal", out _, out _) != Il2CppVrSessionStatus.Ok ||
                        orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) != Il2CppVrSessionStatus.Ok ||
                        orch.RetireFrameLease(fr.LeaseToken, out _) != Il2CppVrSessionStatus.Ok ||
                        boot.ReadDiagnostics(out Il2CppVrBootstrapDiagnostics bd) != Il2CppVrBootstrapStatus.Ok ||
                        !bd.Started || !bd.HasSessionDiagnostics ||
                        !bd.SessionDiagnostics.HasAudioListenerDiagnostics ||
                        !bd.SessionDiagnostics.HasTimePhysicsDiagnostics)
                    {
                        throw new InvalidOperationException($"{label}: bootstrap 1000-frame 7-DLL loop failed at {i}");
                    }
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: bootstrap 1000-frame 7-DLL loop allocated {allocDelta} B");

                Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && !boot.IsStarted && boot.Orchestrator == null &&
                        timeMock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: bootstrap clean Shutdown failed");
            }
        }

        void CheckBootstrapDeferredDisposal(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            ResetMocks();
            {
                var boot = new Il2CppVrRuntimeBootstrap();
                Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                    $"{label}: bootstrap deferred dispose start failed");
                Il2CppVrSessionOrchestrator orch = boot.Orchestrator;

                IntPtr hud = ciMock.OverlayHud();
                IntPtr uiCam = ciMock.UiCam();
                IntPtr rigRoot = rigMock.RigRoot();
                IntPtr depthCam = depthMock.GetMainCamera();
                Il2CppStereoSessionFrameRequest frameReq = StereoMockDll.MakeFrameRequest(1280, 720);
                UgevrIl2CppRigPoseNative vrPose = MakePose(2.0f, 1.5f, 0.5f, 0.0f, 0.0f, 0.0f, 1.0f);
                UgevrIl2CppAudioPoseNative audioPose = MakeAudioPose(2.0f, 1.5f, 0.5f, 0.0f, 0.0f, 0.0f, 1.0f);

                Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot adapt failed");
                Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot write rig failed");
                Require(orch.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: boot depth cfg failed");
                Require(orch.SyncActiveAudioListenerPose(in audioPose, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: boot audio sync failed");
                Require(orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: boot time apply failed");
                Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) == Il2CppVrSessionStatus.Ok,
                    $"{label}: boot render failed");

                ciMock.SetFlags(kCanvasRejectRestoreRenderMode);
                rigMock.SetFlags(kRigRejectRestoreWrite);
                depthMock.SetFlags(kDepthRejectRestoreWriteOnly);
                audioMock.SetFlags(kAudioRejectRestoreWriteOnly);
                timeMock.SetFlags(kTimeRoundRestoreNearby);

                boot.Dispose();
                Require(boot.IsDisposePending && !boot.IsDisposed && boot.RetainedNativeLibraryOnDispose && boot.Orchestrator != null,
                    $"{label}: bootstrap Dispose must defer while lease + 5 restores remain blocked");

                ciMock.SetFlags(0u);
                rigMock.SetFlags(0u);
                depthMock.SetFlags(0u);
                audioMock.SetFlags(0u);
                timeMock.SetFlags(0u);
                Require(boot.Orchestrator.RetireFrameLease(fr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot retire failed");
                Require(boot.Orchestrator.RestoreAllCanvases(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore canvases failed");
                Require(boot.Orchestrator.RestoreAllMounts(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore mounts failed");
                Require(boot.Orchestrator.RestoreAllDepthCameras(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore depth failed");
                Require(boot.Orchestrator.RestoreAllAudioListeners(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore audio failed");
                Require(boot.Orchestrator.RestoreFixedDeltaTime(out _) == Il2CppVrSessionStatus.Ok &&
                        timeMock.GetFixedDeltaTimeDirect() == 0.02f, $"{label}: boot restore time failed");

                Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose &&
                        boot.Orchestrator == null,
                    $"{label}: bootstrap deferred Dispose final Shutdown failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u &&
                    depthMock.ActiveGcHandles() == 0u && audioMock.ActiveGcHandles() == 0u,
                $"{label}: bootstrap deferred Dispose leaked handles");
        }

        void CheckBootstrapNonOwnerDisposal(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            ResetMocks();
            {
                var boot = new Il2CppVrRuntimeBootstrap();
                Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                    $"{label}: bootstrap non-owner start failed");
                var bgDispose = new Thread(() => boot.Dispose());
                bgDispose.Start();
                bgDispose.Join();

                Require(boot.IsDisposePending && !boot.IsDisposed && boot.RetainedNativeLibraryOnDispose,
                    $"{label}: bootstrap non-owner Dispose must defer cleanly");
                Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose,
                    $"{label}: bootstrap owner Shutdown after non-owner Dispose failed");
            }
        }

        void CheckShutdownCallbackDisposal(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            // A synchronous restore callback may request disposal during shutdown or disposal.
            ResetMocks();
            {
                var boot = new Il2CppVrRuntimeBootstrap();
                Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                    $"{label}: bootstrap reentrant shutdown-callback start failed");
                IntPtr depthCam = depthMock.GetMainCamera();
                Require(boot.Orchestrator.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: bootstrap reentrant shutdown-callback depth config failed");

                s_activeCallbackBootstrap = boot;
                s_bootstrapCallbackInvoked = false;
                s_bootstrapCallbackSawBusyShutdown = false;
                s_bootstrapCallbackSawPendingDispose = false;
                delegate* unmanaged[Cdecl]<void> reenterHook = &BootstrapShutdownRestoreReentrantDisposeCallback;
                depthMock.SetReentrancyHook((IntPtr)reenterHook);

                Il2CppVrBootstrapStatus shutSt = boot.Shutdown(out Il2CppVrShutdownResult shutRes);
                depthMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackBootstrap = null;

                Require(shutSt == Il2CppVrBootstrapStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: bootstrap Shutdown with reentrant Dispose callback failed");
                Require(s_bootstrapCallbackInvoked && s_bootstrapCallbackSawBusyShutdown && s_bootstrapCallbackSawPendingDispose,
                    $"{label}: bootstrap Shutdown callback must observe Busy + deferred DisposePending without deadlocking");
                Require(boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose && boot.Orchestrator == null &&
                        depthMock.ActiveGcHandles() == 0u && audioMock.ActiveGcHandles() == 0u,
                    $"{label}: bootstrap Shutdown with reentrant Dispose callback must complete full cleanup");
            }

            ResetMocks();
            {
                var boot = new Il2CppVrRuntimeBootstrap();
                Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                    $"{label}: bootstrap reentrant dispose-callback start failed");
                IntPtr depthCam = depthMock.GetMainCamera();
                Require(boot.Orchestrator.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: bootstrap reentrant dispose-callback depth config failed");

                s_activeCallbackBootstrap = boot;
                s_bootstrapCallbackInvoked = false;
                s_bootstrapCallbackSawBusyShutdown = false;
                s_bootstrapCallbackSawPendingDispose = false;
                delegate* unmanaged[Cdecl]<void> reenterHook = &BootstrapShutdownRestoreReentrantDisposeCallback;
                depthMock.SetReentrancyHook((IntPtr)reenterHook);

                boot.Dispose();
                depthMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackBootstrap = null;

                Require(s_bootstrapCallbackInvoked && s_bootstrapCallbackSawBusyShutdown && s_bootstrapCallbackSawPendingDispose,
                    $"{label}: bootstrap Dispose callback must observe Busy + deferred DisposePending without deadlocking");
                Require(boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose && boot.Orchestrator == null &&
                        depthMock.ActiveGcHandles() == 0u && audioMock.ActiveGcHandles() == 0u,
                    $"{label}: bootstrap Dispose with reentrant Dispose callback must complete full cleanup");
            }
        }

        void CheckStartupCallbackDisposal(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            // A startup callback can request disposal before TryStart returns.
            ResetMocks();
            string tempStartDisposeDir = Path.Combine(pluginDir, "boot-start-dispose-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempStartDisposeDir);
            try
            {
                CopyPlugins(tempStartDisposeDir);

                var startOpts = AllModules(tempStartDisposeDir);
                var boot = new Il2CppVrRuntimeBootstrap();
                s_activeCallbackBootstrap = boot;
                s_bootstrapStartupCallbackInvoked = false;
                s_bootstrapStartupCallbackSawBusyStart = false;
                s_bootstrapStartupCallbackSawPendingDispose = false;
                s_bootstrapStartupCallbackOptions = startOpts;
                s_bootstrapStartupCallbackInitReq = initReq;
                delegate* unmanaged[Cdecl]<void> startDisposeHook = &BootstrapStartupReentrantDisposeCallback;
                depthMock.SetReentrancyHook((IntPtr)startDisposeHook);

                Il2CppVrBootstrapStatus startSt = boot.TryStart(in startOpts, in initReq, out Il2CppVrBootstrapStartResult startRes);
                depthMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackBootstrap = null;

                Require(startSt == Il2CppVrBootstrapStatus.Disposed && startRes.Status == Il2CppVrBootstrapStatus.Disposed,
                    $"{label}: TryStart with reentrant Dispose callback must return Disposed (never Ok)");
                Require(s_bootstrapStartupCallbackInvoked && s_bootstrapStartupCallbackSawBusyStart &&
                        s_bootstrapStartupCallbackSawPendingDispose,
                    $"{label}: TryStart callback must observe Busy + deferred DisposePending without deadlocking");
                Require(boot.IsDisposed && !boot.IsStarted && boot.Orchestrator == null &&
                        !boot.RetainedNativeLibraryOnDispose && depthMock.ActiveGcHandles() == 0u &&
                        audioMock.ActiveGcHandles() == 0u,
                    $"{label}: TryStart with reentrant Dispose callback must finish disposal cleanly");
            }
            finally
            {
                Directory.Delete(tempStartDisposeDir, recursive: true);
            }
        }

        void CheckBootstrapPreflightAndRuntimeDetach(string pluginDir, in Il2CppVrSessionInitRequest initReq)
        {
            ResetMocks();

            // 1. Preflight verifies direct-icall core exports, DLL presence, and shipped OpenXR conflicts.
            var preflightOpts = AllModules(pluginDir);
            preflightOpts.RefuseIfShippedOpenXrLoaded = true;
            using (var boot = new Il2CppVrRuntimeBootstrap())
            {
                Require(boot.Preflight(in preflightOpts, initReq.StereoGameAssemblyModule, out Il2CppVrBootstrapPreflightResult okPre) == Il2CppVrBootstrapStatus.Ok &&
                        okPre.AllDirectIcallCoreExportsPresent &&
                        !okPre.ShippedOpenXrLoaded && !okPre.OpenXrLoaderLoaded,
                    $"{label}: bootstrap Preflight should pass on clean mock environment");

                boot.ModuleLoadedProbeForTest = name => string.Equals(name, "UnityOpenXR.dll", StringComparison.OrdinalIgnoreCase);
                Require(boot.Preflight(in preflightOpts, initReq.StereoGameAssemblyModule, out Il2CppVrBootstrapPreflightResult xrPre) == Il2CppVrBootstrapStatus.ShippedXrConflict &&
                        xrPre.ShippedOpenXrLoaded,
                    $"{label}: bootstrap Preflight must refuse when UnityOpenXR.dll is loaded and RefuseIfShippedOpenXrLoaded=true");
                Require(boot.TryStart(in preflightOpts, in initReq, out Il2CppVrBootstrapStartResult xrStart) == Il2CppVrBootstrapStatus.ShippedXrConflict &&
                        xrStart.ShippedOpenXrLoaded && !boot.IsStarted && boot.Orchestrator == null,
                    $"{label}: bootstrap TryStart must fail closed on ShippedXrConflict before loading DLLs");
            }

            // 2. RuntimeDetachCallback must wait until all GPU leases retire & subsystems shut down,
            //    and execute strictly once (idempotent across Shutdown + ProcessExit).
            int detachCount = 0;
            Il2CppVrBootstrapOptions detachOpts = new Il2CppVrBootstrapOptions
            {
                PluginDirectory = pluginDir,
                EnableStereo = true,
                HookProcessExit = true,
                RuntimeDetachCallback = () => detachCount++,
            };
            using (var boot = new Il2CppVrRuntimeBootstrap())
            {
                Require(boot.TryStart(in detachOpts, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                    $"{label}: bootstrap detach test start failed");
                Il2CppStereoSessionFrameRequest frameReq = StereoMockDll.MakeFrameRequest(1280, 720);
                Require(boot.Orchestrator.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) == Il2CppVrSessionStatus.Ok,
                    $"{label}: bootstrap detach render failed");

                // While lease is active, Shutdown returns PartialShutdown and MUST NOT invoke RuntimeDetachCallback.
                Require(boot.Shutdown(out _) == Il2CppVrBootstrapStatus.PartialShutdown && detachCount == 0,
                    $"{label}: RuntimeDetachCallback must not fire while GPU frame leases are still active");

                Require(boot.Orchestrator.RetireFrameLease(fr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: bootstrap detach retire lease failed");
                Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && detachCount == 1,
                    $"{label}: RuntimeDetachCallback must fire exactly once after clean Shutdown");
                Require(boot.ReadDiagnostics(out Il2CppVrBootstrapDiagnostics diag) == Il2CppVrBootstrapStatus.Ok &&
                        diag.RuntimeDetachInvoked && diag.RuntimeDetachFailures == 0ul,
                    $"{label}: bootstrap diagnostics must record RuntimeDetachInvoked");

                // ProcessExit after clean Shutdown must not double-invoke detach.
                boot.TriggerProcessExitForTest();
                Require(detachCount == 1, $"{label}: ProcessExit after clean Shutdown must not double-detach");
            }

            // 3. ProcessExit detach path invokes RuntimeDetachCallback once even without prior Shutdown.
            int exitDetachCount = 0;
            Il2CppVrBootstrapOptions exitOpts = new Il2CppVrBootstrapOptions
            {
                PluginDirectory = pluginDir,
                EnableStereo = true,
                HookProcessExit = true,
                RuntimeDetachCallback = () => exitDetachCount++,
            };
            using (var boot = new Il2CppVrRuntimeBootstrap())
            {
                Require(boot.TryStart(in exitOpts, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                    $"{label}: bootstrap process-exit start failed");
                boot.TriggerProcessExitForTest();
                boot.TriggerProcessExitForTest();
                Require(exitDetachCount == 1, $"{label}: ProcessExit must invoke RuntimeDetachCallback strictly once");
                Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && exitDetachCount == 1,
                    $"{label}: Shutdown after ProcessExit detach must not double-detach");
            }

            // 4. UGEVR_IL2CPP_DETACH_OPENVR=1 auto-wires RenderBridge UgevrDetachOpenVrRuntime
            //    and ProcessExit hook from environment, executing strictly once on clean Shutdown.
            string prevDetachEnv = Environment.GetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvDetachOpenVr);
            try
            {
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvDetachOpenVr, "1");
                Il2CppVrBootstrapOptions envOpts = Il2CppVrBootstrapOptions.FromEnvironment(pluginDir);
                Require(envOpts.AutoDetachOpenVr && envOpts.HookProcessExit,
                    $"{label}: FromEnvironment must enable AutoDetachOpenVr and HookProcessExit when UGEVR_IL2CPP_DETACH_OPENVR=1");
                Require(Il2CppVrRuntimeBootstrap.AllEnvironmentVariables.Length == 10,
                    $"{label}: AllEnvironmentVariables must list all 10 UGEVR_IL2CPP_* environment variables");

                int bridgeDetachCalls = 0;
                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    boot.RenderBridgeDetachProbeForTest = () => { bridgeDetachCalls++; return 0; };
                    Require(boot.TryStart(in envOpts, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                        $"{label}: env auto-detach start failed");
                    Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                            shutRes.AllSubsystemsShutdown && bridgeDetachCalls == 1,
                        $"{label}: AutoDetachOpenVr must invoke RenderBridge detach once on clean Shutdown");
                    Require(boot.ReadDiagnostics(out Il2CppVrBootstrapDiagnostics diag) == Il2CppVrBootstrapStatus.Ok &&
                            diag.RuntimeDetachInvoked && diag.RenderBridgeDetachAttempted &&
                            diag.LastRuntimeDetachCode == 0 && diag.RuntimeDetachFailures == 0ul,
                        $"{label}: AutoDetachOpenVr diagnostics must record clean bridge detach");
                    boot.TriggerProcessExitForTest();
                    Require(bridgeDetachCalls == 1, $"{label}: ProcessExit must not double-invoke RenderBridge detach");
                }

                // Non-zero native detach return code records failure without throwing.
                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    boot.RenderBridgeDetachProbeForTest = () => -15;
                    Require(boot.TryStart(in envOpts, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                        $"{label}: env auto-detach error-code start failed");
                    Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                            shutRes.AllSubsystemsShutdown,
                        $"{label}: Shutdown must complete even if RenderBridge detach returns non-zero");
                    Require(boot.ReadDiagnostics(out Il2CppVrBootstrapDiagnostics diag) == Il2CppVrBootstrapStatus.Ok &&
                            diag.RenderBridgeDetachAttempted && diag.LastRuntimeDetachCode == -15 &&
                            diag.RuntimeDetachFailures == 1ul,
                        $"{label}: non-zero RenderBridge detach code must be recorded in diagnostics");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvDetachOpenVr, prevDetachEnv);
            }
        }
    }
}
