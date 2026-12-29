#if UGEVR_MONO_D3D12
using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Valve.VR;
using S = Ugevr.UnityD3D12Scheduler;
using Xr = Ugevr.OpenXRD3D11Handoff;

public partial class Injector
{
    S.Live mono12;
    UnityD3D12Eyes eyes12;
    UnityD3D12VrsCamera vrsCamera12;
    HiddenAreaMeshPass hiddenArea12;
    bool nativeHam12;
    bool? xrHamAvailable12;
    static Injector retained12;
    RenderTexture syncTarget12;
    Texture2D syncPixel12;
    S.Frame vrFrame12;
    EyeTargetSize size12, scaledSize12;
    EyeTargetSet scaledTargets12;
    ulong prediction12;
    bool enabled12 = true, warpRequested12, warpSubmitted12;
    int loggedWarp12 = int.MinValue;
    BepInEx.Configuration.ConfigEntry<string> scale12;
    string overrideScale12, unityVersion12;

    void SelectD3D12()
    {
        mono12 = new S.Live();
        unityVersion12 = Application.unityVersion;
        if (!ReferenceEquals(retained12, null)) throw new InvalidOperationException("Previous D3D12 drain incomplete.");
        string plugin = Path.Combine(Application.dataPath, "Plugins/x86_64/" + RuntimeDiscovery.D3D12);
        if (IntPtr.Size != 8 || !File.Exists(plugin))
            throw new FileNotFoundException("Unity D3D12 requires the x64 Unity plugin.", plugin);
        var binding = S.Read();
        if (binding.Generation == 0 || binding.Outstanding || binding.InFlight || binding.OwnerPending ||
            binding.RetirementRequired || binding.Result != S.Result.Ready)
            throw new InvalidOperationException("Unity D3D12 v7 graphics binding unavailable: " + binding.Result);
        ExistingXr.RequireInactive();
        BindTracking();
        cameras = new CameraLifetime(renderActivity);
        eyes12 = new UnityD3D12Eyes(cameras, origin, () => callbacks.Running && isActiveAndEnabled);
        BindPortalMode();
        if (portalMode != null)
        {
            BindStereoHud();
            eyes12.Portal = RenderPredictedPortal;
        }
        eyes12.ClipLimits = BindEyeClips(null, false, out _);
        if (!openXRRequested) eyes12.Editor = BeginEditor12;
        if (!resolved.Pipeline.Supported) throw new InvalidOperationException("Unsupported D3D12 render pipeline.");
        viewport = BindViewport();
        if (GeneralPortalPipeline) eyes12.Pipeline = new PortalPipeline(resolved.Pipeline);
        else if (!resolved.Pipeline.IsBuiltIn)
        {
            srpCamera = CreateCameraPass(resolved.Pipeline.Kind == RenderPipelineKind.Universal);
            try { eyes12.Pipeline = new OpenXrSrpEyes(srpCamera); }
            catch { srpCamera.Dispose(); srpCamera = null; throw; }
        }
        BindRuntimePacing();
        InitializeSrpCoordinator();
        eyes12.CoordinatorHost = srpCoordinator;
        eyes12.SelectTargets = SelectTargets12;
        scale12 = Config.Bind("Rendering", "RenderScale", openXRRequested ? "1" : "auto",
            "Per-axis multiplier of the runtime recommendation.");
        IntPtr compositorPtr = IntPtr.Zero;
        bool warp = false;
        if (openXRRequested)
        {
            RequireStandalone(resolved.Route.PathToLoader, plugin);
            overrideScale12 = Environment.GetEnvironmentVariable(EyeTargetSize.EnvironmentKey);
            if (pairedActions || motion.Enabled)
                throw new InvalidOperationException("OpenXR D3D12 does not provide paired action transport.");
            string configuredWarp = Config.Bind("Rendering", "OpenXrSpaceWarp", OpenXRSpaceWarp.DefaultConfigValue,
                OpenXRSpaceWarp.ConfigDescription).Value;
            var warpMode = resolved.ResolveSpaceWarp(configuredWarp,
                OpenXRBuiltInOwner.SupportsWarp(eyes12.Pipeline), SystemInfo.supportsMotionVectors);
            warp = warpMode != OpenXrSpaceWarpMode.Off && String.IsNullOrEmpty(resolved.SpaceWarpUnavailableReason);
            InitializeOpenXrHdrpProfile(eyes12.Pipeline, warp);
            warpRequested12 = warp;
            warpSubmitted12 = false;
            if (!warp)
            {
                loggedWarp12 = -2;
                Logger.LogInfo("OPENXR_SPACEWARP route=d3d12 requested=0 runtimeEnabled=0 active=0");
            }
            else loggedWarp12 = -1;
            eyes12.ConfigureSpaceWarp(resolved.SpaceWarpConfiguredMode, resolved.SpaceWarpUnavailableReason);
            Logger.LogInfo("OPENXR_SPACE_WARP_INIT route=d3d12 " + eyes12.ReadSpaceWarpDiagnostics().FormatSummary());
        }
        else
        {
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
                session = resolved.CreateReporter(process.Id);
            session.Callbacks = callbacks;
            session.UseBackgroundFiles();
            origin.Offset = session.AppliedCamera;
            overrideScale12 = session.StartupValue(EyeTargetSize.EnvironmentKey);
            session.StartupRenderScale = overrideScale12 ?? scale12.Value;
            var error = EVRInitError.None;
            system = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);
            if (system == null || error != EVRInitError.None) throw new InvalidOperationException("OpenVR init failed: " + error);
            compositor = OpenVR.Compositor;
            compositorPtr = OpenVR.GetGenericInterface(OpenVR.IVRCompositor_Version, ref error);
            if (compositor == null || compositorPtr == IntPtr.Zero || error != EVRInitError.None)
                throw new InvalidOperationException("OpenVR compositor unavailable: " + error);
            compositor.SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
        }
        syncTarget12 = OpenXREyeTarget.Create(1, 1, out _);
        syncPixel12 = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        mono12.Start(binding.Generation, compositorPtr, openXRRequested ? resolved.Route.PathToLoader : null,
            resolved.EyeTracked, warp);
        StartD3D12Vrs();
        StartD3D12HiddenArea();
        InitializePerformancePresets();
        AcquireBackground();
        Logger.LogInfo("Selected " + RuntimeDiscovery.D3D12 + " " + resolved.RouteLabel + " generation=" + binding.Generation);
    }

    partial void TryCreateD3D12SpatialUpscaler(bool openXr, Action<string> log, ref ISpatialUpscaler upscaler)
    {
        if (mono12 == null) return;
        D3D12SpatialUpscalerBridge bridge = null;
        try
        {
            bridge = new D3D12SpatialUpscalerBridge();
            if (!bridge.IsAvailable)
            {
                bridge.Dispose();
                return;
            }
            upscaler = bridge;
        }
        catch (Exception error)
        {
            if (bridge != null) bridge.Dispose();
            if (log != null) log("D3D12_CAS_UNAVAILABLE reason=" + error.Message);
        }
    }

    void StartD3D12HiddenArea()
    {
        bool requested = Config.Bind("Rendering", "HiddenAreaMesh", true,
            "Mask pixels outside the headset lens visibility area before opaque geometry.").Value;
        resolved.BindHiddenArea(requested);
        if (!resolved.HiddenArea || eyes12 == null) return;

        if (openXRRequested)
        {
            // The first valid FOV arrives with Predict, after startup.
            if (resolved.Pipeline.IsBuiltIn) nativeHam12 = true;
            else
            {
                hiddenArea12 = new HiddenAreaMeshPass(S.UgevrD3D12ReadXRHam, true, msg => Logger.LogInfo(msg));
                hiddenArea12.RebindPipeline(resolved.Pipeline.Kind, true);
                hiddenArea12.ReportAvailability = reason => resolved.ReportHiddenArea(
                    reason == "no_mesh" ? "openxr_visibility_mask_unavailable" : reason);
                eyes12.HiddenArea = hiddenArea12;
            }
            return;
        }

        if (system != null && resolved.Pipeline.IsBuiltIn)
        {
            try
            {
                bool leftOk = UploadOpenVrHam12(0u);
                bool rightOk = leftOk && UploadOpenVrHam12(1u);
                if (rightOk)
                {
                    nativeHam12 = true;
                    eyes12.NativeHam = true;
                    resolved.ReportHiddenArea(null);
                    Logger.LogInfo("D3D12_HAM_ENABLED route=" + resolved.RouteLabel + " mode=native_depth");
                }
                else
                {
                    S.HamClear();
                }
            }
            catch (Exception error)
            {
                S.HamClear();
                Logger.LogWarning("D3D12_HAM_FALLBACK reason=" + error.Message);
            }
        }
        else if (!resolved.Pipeline.IsBuiltIn)
        {
            hiddenArea12 = new HiddenAreaMeshPass(false, true,
                msg => Logger.LogInfo(msg), resolved.Pipeline.Kind)
            {
                ReportAvailability = resolved.ReportHiddenArea
            };
            eyes12.HiddenArea = hiddenArea12;
        }
    }

    void SyncOpenXrHam12()
    {
        if (!nativeHam12) return;
        bool available = S.SyncXRHam();
        eyes12.NativeHam = available;
        if (xrHamAvailable12 == available) return;
        xrHamAvailable12 = available;
        resolved.ReportHiddenArea(available ? null : "openxr_visibility_mask_unavailable");
        if (available) Logger.LogInfo("D3D12_HAM_ENABLED route=" + resolved.RouteLabel + " mode=native_depth");
    }

    bool UploadOpenVrHam12(uint eyeIndex)
    {
        var mesh = system.GetHiddenAreaMesh((EVREye)eyeIndex, EHiddenAreaMeshType.k_eHiddenAreaMesh_Standard);
        if (mesh.unTriangleCount == 0 || mesh.pVertexData == IntPtr.Zero) return false;
        int vertexCount = checked((int)mesh.unTriangleCount * 3);
        if (vertexCount <= 0 || vertexCount > 65532) return false;
        var xy = new float[vertexCount * 2];
        System.Runtime.InteropServices.Marshal.Copy(mesh.pVertexData, xy, 0, xy.Length);
        for (int i = 0; i < xy.Length; i += 2)
        {
            // OpenVR unit view coordinates are Y-up; D3D12 OpenVR submission uses inverted V bounds (1 -> 0).
            float x = 2f * xy[i] - 1f;
            float y = 2f * (1f - xy[i + 1]) - 1f;
            if (Single.IsNaN(x) || Single.IsInfinity(x) || Single.IsNaN(y) || Single.IsInfinity(y)) return false;
            xy[i] = x;
            xy[i + 1] = y;
        }
        return S.HamUpload(eyeIndex, xy, 1ul);
    }

    void StopD3D12HiddenArea()
    {
        if (eyes12 != null)
        {
            eyes12.NativeHam = false;
            eyes12.HiddenArea = null;
        }
        if (nativeHam12)
        {
            nativeHam12 = false;
            xrHamAvailable12 = null;
            try { S.HamClear(); }
            catch (Exception) { }
        }
        if (hiddenArea12 != null)
        {
            hiddenArea12.Dispose();
            hiddenArea12 = null;
        }
    }

    void StartD3D12Vrs()
    {
        if (vrsCamera12 == null && resolved.Preset != FoveatedRenderingPreset.Off && resolved.Pipeline.Supported)
        {
            vrsCamera12 = UnityD3D12VrsCamera.TryCreate(resolved.Preset, resolved.VrsPassScope,
                !resolved.Pipeline.IsBuiltIn, msg => Logger.LogWarning(msg));
            if (vrsCamera12 != null)
            {
                if (openXRRequested)
                    vrsCamera12.ConfigureOpenXrEyeGaze(resolved.EyeTracked, resolved.GazeThreshold, msg => Logger.LogInfo(msg));
                Logger.LogInfo("D3D12_VRS_ENABLED route=" + resolved.RouteLabel +
                    " preset=" + vrsCamera12.Preset +
                    " scope=" + vrsCamera12.PassScope +
                    " srp=" + (!resolved.Pipeline.IsBuiltIn ? "true" : "false") +
                    " eyeTracked=" + (resolved.EyeTracked ? "true" : "false"));
            }
        }
        if (eyes12 != null) eyes12.VrsCamera = vrsCamera12;
        resolved.ReportVrs(vrsCamera12 != null, false, isD3D12: true);
    }

    void StopD3D12Vrs()
    {
        var camera = vrsCamera12;
        vrsCamera12 = null;
        if (eyes12 != null) eyes12.VrsCamera = null;
        if (camera != null) camera.Dispose();
    }

    // Force delivery only when the render thread has not caught up. Reuse the
    // one-pixel readback across predictions, queue barriers and shutdown.
    void Join12()
    {
        if (!S.Read().Outstanding) return;
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = syncTarget12;
            syncPixel12.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
        }
        finally { RenderTexture.active = previous; }
        if (S.Read().Outstanding) throw new InvalidOperationException("D3D12 callback delivery unconfirmed.");
    }

    void Ready12()
    {
        Join12();
        if (mono12.Ready()) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!mono12.Ready())
        {
            if (System.Diagnostics.Stopwatch.GetTimestamp() - start > System.Diagnostics.Stopwatch.Frequency)
                throw new TimeoutException("D3D12 producer fence pending.");
            System.Threading.Thread.Sleep(0);
        }
    }

    void PumpD3D12()
    {
        if (!callbacks.EnterWork()) { callbacks.RetryDrain(); return; }
        try
        {
            ObserveFrameTime();
            PrepareDesktop();
            ExistingXr.RequireInactive();
            Ready12();
            TickAgentContext();
            if (openXRRequested) PumpXR12();
            else PumpVR12();
        }
        catch (Exception error) { FailD3D12(error, false); }
        finally
        {
            try { FinishPerformancePair(); }
            finally { callbacks.LeaveWork(); }
        }
    }

    // OpenXR color must match the negotiated swapchain. Resolve scaled
    // draws into the fixed pair. Warp requires full-size depth and motion.
    EyeTargetSet SelectTargets12(int width, int height)
    {
        if (!openXRRequested) return SelectOpenXrTargets(width, height);
        var scale = overrideScale12 ?? scale12.Value;
        if (scaledSize12 == null || scaledSize12.RecommendedWidth != width ||
            scaledSize12.RecommendedHeight != height || renderScale != scale)
        {
            scaledSize12 = new EyeTargetSize((uint)width, (uint)height, scale, SystemInfo.maxTextureSize);
            renderScale = scale;
            if (scaledTargets12 != null) DestroyPrivateTargets(scaledTargets12);
            scaledTargets12 = null;
        }
        var w = scaledSize12.Width;
        var h = scaledSize12.Height;
        var adjusted = SelectOpenXrTargets(w, h);
        if (adjusted != null || (width == w && height == h)) return adjusted;
        if (scaledTargets12 != null && (!OpenXREyeTarget.Matches(scaledTargets12.Eyes[0], w, h, false) ||
            !OpenXREyeTarget.Matches(scaledTargets12.Eyes[1], w, h, false)))
        {
            DestroyPrivateTargets(scaledTargets12);
            scaledTargets12 = null;
        }
        if (scaledTargets12 == null) scaledTargets12 = AllocateOpenXrTargets(scaledSize12);
        return scaledTargets12;
    }

    bool Draw12(Xr.Prediction prediction)
    {
        RefreshPerformancePresets();
        if (!callbacks.Running || !eyes12.Draw(SelectCamera(), prediction, unitsPerMeter, retainGameTilt, mono12.Warp))
        {
            runtimePacing?.Suspend();
            return false;
        }
        mono12.Prepare(eyes12.Input);
        Ready12();
        if (S.CasFailed())
        {
            Logger.LogWarning("D3D12_CAS_RENDER_FAILED action=skip_frame_fallback_bilinear");
            RefreshDynamicAdmission();
            runtimePacing?.Suspend();
            return false;
        }
        return callbacks.Running;
    }

    void Confirm12(ulong owner, ulong number)
    {
        if (!CommitStereoPair(owner, number)) throw new InvalidOperationException("D3D12 submission identity mismatch.");
        runtimePacing?.OnValidPose();
        renderActivity.Submitted(Time.realtimeSinceStartup);
        ++submittedPairs;
        if (frameOpenXr != null)
        {
            frameOpenXr.EyeTarget = size12;
            ++framePairs;
            PublishFrameStatus(true, null, false);
        }
    }

    void PumpXR12()
    {
        var status = S.UgevrD3D12XRStatus();
        if (status.Phase == S.XRPhase.Copying)
        {
            mono12.XR(S.XRStep.Fence);
            Ready12();
            status = S.UgevrD3D12XRStatus();
            if (status.Phase == S.XRPhase.Copying) return;
        }
        if (status.Phase != S.XRPhase.Waiting && status.Phase != S.XRPhase.Ready)
            throw new InvalidOperationException("D3D12 OpenXR stopped: " + status.Outcome + " " + status.Transfer + " " + status.Failure);
        if (status.Transfer != S.Result.Ready && status.Transfer != S.Result.Complete)
            throw new InvalidOperationException("D3D12 OpenXR transfer failed: " + status.Transfer);
        if (warpRequested12 && loggedWarp12 == -1)
        {
            loggedWarp12 = mono12.Warp ? 1 : 0;
            Logger.LogInfo(loggedWarp12 == 1
                ? "OPENXR_SPACEWARP route=d3d12 requested=1 runtimeEnabled=1 active=0"
                : "OPENXR_SPACEWARP route=d3d12 requested=1 runtimeEnabled=0 active=0");
        }
        if (status.Outcome == S.XROutcome.Submitted && submission.Pending)
        {
            Confirm12(status.Frame.Generation, status.Frame.Number);
            if (warpRequested12 && warpSubmitted12 && loggedWarp12 < 2)
            {
                loggedWarp12 = 2;
                Logger.LogInfo("OPENXR_SPACEWARP route=d3d12 requested=1 runtimeEnabled=1 active=1");
            }
        }
        else
        {
            warpSubmitted12 = false;
            if (submission.Pending && status.Outcome != S.XROutcome.Predicted && status.Outcome != S.XROutcome.Inactive)
                eyes12.NotifySpaceWarpFault("submission_fault");
            submission.Discard();
            eyes12.ResetHistory();
            runtimePacing?.Suspend();
        }
        if (!callbacks.Running) return;
        var next = new S.XRFrame { Generation = status.Frame.Generation, Number = ++prediction12 };
        mono12.XR(S.XRStep.Predict, next);
        Ready12();
        status = S.UgevrD3D12XRStatus();
        if (status.Phase != S.XRPhase.Predicted) return;
        SyncOpenXrHam12();
        var frame = status.Frame;
        var size = size12;
        if (size == null || size.RecommendedWidth != status.Width || size.RecommendedHeight != status.Height)
            size12 = new EyeTargetSize(status.Width, status.Height, "1", SystemInfo.maxTextureSize);
        var prediction = new Xr.Prediction {
            Id = new Xr.Frame { Generation = frame.Generation, Number = frame.Number, DisplayTime = frame.DisplayTime },
            Width = status.Width, Height = status.Height,
            Left = UnityD3D12Eyes.View(status.Left), Right = UnityD3D12Eyes.View(status.Right)
        };
        long renderStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Draw12(prediction))
        {
            var snapshot = eyes12.Snapshot(frame, mono12.Output);
            if (eyes12.SpaceWarpExpectsSnapshot && !snapshot.HasValue)
                eyes12.NotifySpaceWarpFault("native_motion_rejected");
            mono12.XR(S.XRStep.Finish, frame, snapshot);
            submission.Schedule(frame.Generation, frame.Number, frame.DisplayTime);
            warpSubmitted12 = snapshot.HasValue;
            eyes12.ObserveSpaceWarpFrameTiming(renderStart, System.Diagnostics.Stopwatch.GetTimestamp());
        }
        else
        {
            warpSubmitted12 = false;
            if (callbacks.Running)
            {
                eyes12.NotifySpaceWarpPaused("frame_skipped");
                mono12.XR(S.XRStep.Skip, frame);
            }
        }
    }

    void PumpVR12()
    {
        var status = S.Read();
        if (status.InFlight)
        {
            mono12.VR(vrFrame12, true);
            Ready12();
            status = S.Read();
            if (status.InFlight) return;
        }
        var outcome = S.UgevrD3D12Outcome();
        if (status.OwnerPending && outcome.Transfer != S.Result.Complete)
            throw new InvalidOperationException("OpenVR transfer failed: " + outcome.Transfer);
        mono12.Prepare(default, true);
        Ready12();
        if (status.OwnerPending)
        {
            if (!S.TryDrain(false)) return;
            session.RecordEyeSubmission(vrFrame12.Generation, vrFrame12.Number, (int)outcome.Status, outcome.Left, outcome.Right);
            if (outcome.Frame.Number != vrFrame12.Number || outcome.Frame.Generation != vrFrame12.Generation ||
                outcome.Frame.Revision != vrFrame12.Revision)
                throw new InvalidOperationException("OpenVR submission identity changed.");
            if (portalMode != null && outcome.Status == S.Submission.Rejected &&
                PortalOpenVrTracking.FocusLost((int)EVRCompositorError.DoNotHaveFocus, outcome.Left, outcome.Right))
            {
                submission.Discard();
                SuspendOpenVrPortal("submit_focus");
                return;
            }
            if (outcome.Status != S.Submission.Submitted)
                throw new InvalidOperationException("OpenVR submit failed: " + outcome.Left + "," + outcome.Right);
            Confirm12(vrFrame12.Generation, vrFrame12.Number);
        }
        if (portalMode != null && (mono12.Output.Tracked == 0 ||
            !PortalOpenVrTracking.Valid(mono12.Output.Head) || PortalCovered()))
        {
            SuspendOpenVrPortal("dashboard_or_tracking");
            return;
        }
        if (mono12.Output.Tracked == 0) { runtimePacing?.Suspend(); return; }
        var head = StereoOptics.Pose(mono12.Output.Head);
        if (portalMode != null && !AcceptOpenVrPortal(head)) return;
        var optics = new StereoOptics(system);
        uint width = 0, height = 0;
        system.GetRecommendedRenderTargetSize(ref width, ref height);
        var command = session.Poll(DateTime.UtcNow);
        if (command != null) ApplyCommand12(command, head, width, height);
        var scale = overrideScale12 ?? scale12.Value;
        var size = size12;
        if (size == null || width != size.RecommendedWidth || height != size.RecommendedHeight || scale != renderScale)
        {
            session.EyeTarget = size12 = size = new EyeTargetSize(width, height, scale, SystemInfo.maxTextureSize);
            renderScale = scale;
            ++vrFrame12.Revision;
        }
        session.Publish(DateTime.UtcNow, unityVersion12, callbacks.Ready, true, enabled12 && submittedPairs > 0,
            submittedPairs, false, mono12.Generation, vrFrame12.Number, cameras.CurrentSelection);
        if (!enabled12) { runtimePacing?.Suspend(); return; }
        vrFrame12.Generation = mono12.Generation;
        ++vrFrame12.Number;
        var prediction = new Xr.Prediction {
            Id = new Xr.Frame { Generation = mono12.Generation, Number = vrFrame12.Number },
            Width = (uint)size.Width, Height = (uint)size.Height,
            Left = UnityD3D12Eyes.View(head, optics[0]), Right = UnityD3D12Eyes.View(head, optics[1])
        };
        if (Draw12(prediction))
        {
            mono12.VR(vrFrame12, false);
            submission.Schedule(vrFrame12.Generation, vrFrame12.Number);
        }
    }

    void ApplyCommand12(SessionCommand command, RigidPose head, uint width, uint height)
    {
        if (command.RenderScale != null)
        {
            try
            {
                var size = new EyeTargetSize(width, height, command.RenderScale, SystemInfo.maxTextureSize);
                overrideScale12 = size.Scale;
                session.AcknowledgeReload(command, null);
            }
            catch (ArgumentException error) { session.AcknowledgeReload(command, error); }
            return;
        }
        if (IsAgentCommand(command.Extension))
        {
            AcknowledgeAgentCommand(session, command);
            return;
        }
        if (command.Extension != null || command.Components != null || command.PanelPlacement.HasValue)
        {
            session.AcknowledgeReload(command, new InvalidOperationException("Unsupported D3D12 session command."));
            return;
        }
        if (enabled12 && !command.Enabled) StopAgentContext();
        enabled12 = command.Enabled;
        if (command.Camera != null) origin.Offset = session.AppliedCamera = command.Camera;
        if (command.Units.HasValue) unitsPerMeter = command.Units.Value;
        if (command.Tilt.HasValue) retainGameTilt = command.Tilt.Value;
        if (command.Recenter != null)
        {
            origin.Recenter(command.Recenter, head);
            portalMode?.Recenter();
        }
        session.Acknowledge(command);
    }

    void FailD3D12(Exception error, bool startup)
    {
        try
        {
            resolved.Failure(startup, error);
            Logger.LogError("D3D12 stereo stopped. " + error);
            if (session != null) session.LastError = error.Message;
            PublishFrameStatus(false, error.Message, false);
        }
        finally { callbacks.Stop(); }
    }

    void RetireD3D12(bool final)
    {
        StopAgentContext();
        StopD3D12HiddenArea();
        StopD3D12Vrs();
        if (openXRRequested && eyes12 != null)
            Logger.LogInfo("OPENXR_SPACE_WARP_SUMMARY route=d3d12 " + eyes12.ReadSpaceWarpDiagnostics().FormatSummary());
        submission.Discard();
        FlushFrameTimeBaseline(System.Diagnostics.Stopwatch.GetTimestamp(), true);
        DisposeOpenXrHdrpProfile();
        runtimePacing?.Disable();
        RestoreBackground();
        ClosePairedActions(false);
        PublishFrameStatus(false, null, true);
        if (session != null)
        {
            session.Publish(DateTime.UtcNow, unityVersion12, false, false, false, submittedPairs, true);
            session.Files?.Flush(2000);
        }
    }

    bool DrainD3D12()
    {
        if (mono12.Open) retained12 = this;
        try
        {
            if (mono12.Open)
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                while (true)
                {
                    Join12();
                    var state = S.Read();
                    if (openXRRequested && state.OwnerPending && S.UgevrD3D12XRStatus().Phase != S.XRPhase.Closed)
                        mono12.XR(S.XRStep.Stop);
                    else if (!openXRRequested && state.InFlight)
                        mono12.VR(vrFrame12, true);
                    else if (S.TryDrain(true)) break;
                    else if (!openXRRequested && state.OwnerPending && system != null && mono12.Ready())
                    {
                        OpenVR.Shutdown();
                        system = null;
                        compositor = null;
                        if (S.UgevrD3D12MonoClosedVR(mono12.Generation) != 1)
                            throw new InvalidOperationException("OpenVR terminal retirement refused.");
                    }
                    if (System.Diagnostics.Stopwatch.GetTimestamp() - start > 2 * System.Diagnostics.Stopwatch.Frequency)
                        throw new TimeoutException("D3D12 GPU or compositor retirement unconfirmed.");
                    System.Threading.Thread.Sleep(1);
                }
            }
            if (system != null) { OpenVR.Shutdown(); system = null; compositor = null; }
            StopD3D12HiddenArea();
            StopD3D12Vrs();
            mono12.Dispose();
            if (syncPixel12) Destroy(syncPixel12);
            OpenXREyeTarget.Retire(syncTarget12);
            StopPredictedPortal();
            eyes12?.Dispose();
            if (scaledTargets12 != null) DestroyPrivateTargets(scaledTargets12);
            scaledTargets12 = null;
            DisposeOpenXrHdrpProfile();
            DisposePerformancePresets();
            DisposeSrpCoordinator();
            if (ReferenceEquals(retained12, this)) retained12 = null;
            return true;
        }
        catch (Exception error)
        {
            Logger.LogError("D3D12 cleanup retained pending retirement. " + error);
            return false;
        }
    }
}
#endif
