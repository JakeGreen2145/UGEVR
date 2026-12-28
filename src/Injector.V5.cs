#if UGEVR_V5_MONO
using System;
using System.IO;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    V5Lease v5;
    int v5CleanupTicks;
    static V5Lease retainedV5;

    [System.Runtime.InteropServices.DllImport("UgevrV5Transport")]
    static extern IntPtr V5AcquireVrsDevice();

    void ProbeV5Vrs()
    {
        if (v5.VrsProbe != null || resolved.Preset == FoveatedRenderingPreset.Off) return;
        IntPtr device = IntPtr.Zero;
        try
        {
            device = V5AcquireVrsDevice();
            var host = D3D12FoveatedVrsRuntimeHost.TryStart(true,
                new D3D12FoveatedVrsPrerequisites { D3D12Device = device, Preset = (uint)resolved.Preset }, null, null, msg => Logger.LogWarning(msg));
            if (host == null) return;
            // Unity 2019's IUnityGraphicsD3D12v5 exposes ExecuteCommandList for
            // copies. Shading state on a separate list cannot affect scene draws.
            v5.VrsProbe = host;
            if (!v5.CloseVrsProbe())
            {
                Logger.LogWarning("D3D12_VRS_DRAIN_INCOMPLETE reason=scene_command_list_unavailable");
                return;
            }
            Logger.LogWarning("D3D12_VRS_DISABLED reason=unity_v5_scene_command_list_unavailable tier2=1");
        }
        catch (Exception error) { Logger.LogWarning("D3D12_VRS_DISABLED reason=" + error.Message); }
        finally { if (device != IntPtr.Zero) System.Runtime.InteropServices.Marshal.Release(device); }
    }

    sealed class V5Lease
    {
        internal readonly V5RenderTransport Transport;
        readonly string loader;
        readonly SrpCoordinatorRuntimeHost coordinatorHost;
        CameraLifetime selection;
        long token;
        V5CameraBinding eyes;
        float deadline;
        internal ulong Pairs;
        internal bool Continuous = true;
        internal V5RenderTransport.Identity LastRetired;
        internal long SelectionToken { get { return token; } }
        internal bool Submitting { get { return eyes != null && eyes.Submitting; } }
        internal ulong Revision { get { return eyes == null ? 0 : eyes.Revision; } }
        internal bool Started, Closed;

        internal V5Lease(string path, bool resolve4x, int scaleMilli, SrpCoordinatorRuntimeHost coordinatorHost = null)
        {
            loader = path;
            this.coordinatorHost = coordinatorHost;
            Transport = new V5RenderTransport(GL.IssuePluginEvent, resolve4x, scaleMilli);
        }

        internal void Start(DesktopRenderSuppression desktop)
        {
            selection = new CameraLifetime(new RenderActivity());
            if (desktop != null) selection.Releasing += desktop.Restore;
            deadline = Time.realtimeSinceStartup + 30;
            Started = true;
            Transport.Start();
        }

        RenderTexture Allocate(int width, int height)
        {
            if (Transport.Resolve4x && SystemInfo.supportsMultisampledTextures <= 0)
                throw new NotSupportedException("V5 requires multisampled textures.");
            return OpenXREyeTarget.Create(width, height, out _, Transport.Resolve4x);
        }

        internal bool Tick(Camera camera, Func<bool> stillOwned)
        {
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("V5 startup or stereo pair timed out.");
            if (eyes == null)
            {
                if (!Transport.Initialized() || !CameraLifetime.DesktopCandidate(camera)) return false;
                if (camera.clearFlags != CameraClearFlags.SolidColor && camera.clearFlags != CameraClearFlags.Skybox)
                    throw new NotSupportedException("V5 requires a color-clearing desktop camera.");
                token = selection.Select(camera);
                int width, height;
                if (!Transport.Open(loader, out width, out height))
                    throw new InvalidOperationException("D3D12 OpenXR loader or stereo negotiation refused.");
                eyes = new V5CameraBinding(Transport, camera,
                    delegate { return stillOwned() && selection.Valid(token); }, Allocate,
                    OpenXREyeTarget.Retire,
                    delegate { return (int)Screen.fullScreenMode; })
                {
                    CoordinatorHost = coordinatorHost
                };
                eyes.Bind(width, height);
            }
            if (!ReferenceEquals(selection.Current, camera)) throw new InvalidOperationException("Desktop camera changed.");
            var prior = Transport.Current;
            if (!eyes.Tick(Continuous)) return false;
            LastRetired = prior;
            ++Pairs;
            deadline = Time.realtimeSinceStartup + 30;
            return true;
        }

        internal D3D12FoveatedVrsRuntimeHost VrsProbe;

        internal bool CloseVrsProbe()
        {
            if (VrsProbe == null) return true;
            if (!VrsProbe.TryShutdown("scene_command_list_unavailable")) return false;
            VrsProbe = null;
            return true;
        }

        internal bool Close()
        {
            if (Closed) return true;
            if (selection != null) { selection.Dispose(); selection = null; }
            if (Started && !(eyes == null ? Transport.Stop() : eyes.Stop())) return false;
            if (!CloseVrsProbe()) return false;
            Closed = true;
            return true;
        }
    }

    void RequireV5Ownership()
    {
        if (!OwnsOpenXR()) throw new InvalidOperationException("V5 ownership lost.");
        V5MonoOptions.RequireRuntime(ViewmodelPass.BuiltIn,
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12,
            QualitySettings.activeColorSpace == ColorSpace.Linear);
    }

    void StartV5Mono()
    {
        var path = launch.PathToLoader;
        if (path == null) { StopOpenXR(); return; }
        var plugin = Path.Combine(Application.dataPath, "Plugins/x86_64/UgevrV5Transport.dll");
        if (!OwnsOpenXR() || !String.IsNullOrEmpty(launchDirectory))
            throw new InvalidOperationException("Standalone V5 requires exclusive runtime ownership.");
        if (Application.unityVersion != "2019.4.31f1")
            throw new NotSupportedException("Requires Unity 2019.4.31f1 x64 Mono Built-in linear D3D12.");
        RequireStandalone(path, plugin);
        RequireV5Ownership();
        BindStandalonePresentation(false);
        decisions.Record(SessionFeature.Vrs, resolved.Preset != FoveatedRenderingPreset.Off,
            false, "unity_v5_scene_command_list_unavailable");
        v5 = retainedV5 = new V5Lease(path, launch.Resolve4x, launch.ScaleMilli, srpCoordinator);
        v5.Start(desktopSuppression);
        InitializeV5NativeInputHost();
        if (desktopSuppression != null) StartCoroutine(RestoreV5DesktopAtEndOfFrame());
        Logger.LogInfo(launch.Resolve4x ? "UGEVR_V5_MONO starting 4x MSAA" : "UGEVR_V5_MONO starting");
    }

    // Restore before game Update scripts run. Update and PumpV5Mono also
    // cover frames where Unity skips WaitForEndOfFrame.
    System.Collections.IEnumerator RestoreV5DesktopAtEndOfFrame()
    {
        var end = new WaitForEndOfFrame();
        while (!stopXR)
        {
            yield return end;
            if (!stopXR)
            {
                try { desktopSuppression.BeforeUpdate(); }
                catch (Exception error) { FailStandalone(error); }
            }
        }
    }

    Func<bool> CreateV5OwnershipCheck(Camera boundCamera)
    {
        return delegate {
            RequireV5Ownership();
            return ReferenceEquals(SelectCamera(), boundCamera);
        };
    }

    void PumpV5Mono()
    {
        RequireV5Ownership();
        var selected = SelectCamera();
        var previous = v5.Revision;
        // V5Lease only captures stillOwned when creating its V5CameraBinding.
        // Keep closure creation in a separate method so C# does not hoist a
        // display class into PumpV5Mono on steady-state frames.
        bool retired = v5.Tick(selected, previous != 0 ? null : CreateV5OwnershipCheck(selected));
        // A single tick can retire the prior fence and schedule the next
        // copy. Consume the old identity before inspecting the new binding.
        if (retired && !CommitStereoPair(v5.LastRetired.Frame.Generation, v5.LastRetired.Frame.Number))
            throw new InvalidOperationException("Unexpected V5 stereo retirement.");
        if (v5.Revision != previous) submission = default(StereoSubmission);
        if (v5.Submitting && !submission.Pending)
        {
            var frame = v5.Transport.Current.Frame;
            submission.Schedule(frame.Generation, frame.Number, frame.DisplayTime);
        }
        V5Presentation.AfterTick(runtimePacing, desktopSuppression, retired, v5.Submitting && !stopXR,
            selected, v5.SelectionToken, v5.LastRetired.Frame.Generation,
            retired && desktopSuppression != null ? SelectCamera() : null);
        TickV5NativeInputHost();
        if (previous == 0 && v5.Revision != 0) ProbeV5Vrs();
        if (previous != 0 && v5.Revision != previous)
            Logger.LogInfo("UGEVR_V5_MONO rebound revision=" + v5.Revision + " pairs=" + v5.Pairs);
        if (v5.Revision != previous)
        {
            var t = v5.Transport;
            Logger.LogInfo("UGEVR_V5_MONO extent revision=" + v5.Revision +
                " recommended=" + t.RecommendedWidth + "x" + t.RecommendedHeight +
                " allocated=" + t.AllocatedWidth + "x" + t.AllocatedHeight +
                " scaleMilli=" + t.ScaleMilli);
        }
        if (retired && (v5.Pairs == 1 || v5.Pairs % 48 == 0))
        {
            var id = v5.LastRetired;
            Logger.LogInfo("UGEVR_V5_MONO pairs=" + v5.Pairs + " frame=" + id.Frame.Number +
                " time=" + id.Frame.DisplayTime + " epoch=" + id.Epoch);
        }
    }

    bool DrainOpenXR()
    {
        if (v5 == null) { DisposeSrpCoordinator(); return true; }
        ++v5CleanupTicks;
        try
        {
            // Disable can be the last tick. Order a canceled copy and then its
            // marker. If either fence is still pending keep the full lease.
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                if (v5.Close())
                {
                    Logger.LogInfo("UGEVR_V5_MONO drained pairs=" + v5.Pairs);
                    retainedV5 = v5 = null;
                    DisposeSrpCoordinator();
                    return true;
                }
                if (v5CleanupTicks > 1 && isActiveAndEnabled) break;
                if (attempt < 2) FlushOpenXR();
            }
            if (v5CleanupTicks == 1) Logger.LogWarning("UGEVR_V5_MONO retirement pending");
            if (v5CleanupTicks == 60) Logger.LogError("UGEVR_V5_MONO retained after retirement timeout");
        }
        catch (Exception error) { Logger.LogError("UGEVR_V5_MONO retained " + error); }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("UgevrV5Transport")]
    static extern int V5EnableActions();
    [System.Runtime.InteropServices.DllImport("UgevrV5Transport")]
    static extern int V5ReadActions(ref V5RenderTransport.Identity expected, out ActionPair sample);

    void ReportV5Input(InputAdmission admission)
    {
        decisions.Input(admission, inputOptions.Poses ? (bool?)false : null, inputOptions.Haptics ? (bool?)false : null);
    }

    void InitializeV5NativeInputHost()
    {
        if (!TryBeginNativeInput("v5_resume_retry", out var routing)) return;
        var source = new OpenXrNativeInputControllerSource();
        nativeInputHost = NativeInputRuntimeHost.TryStart(routing, source, null, Logger.LogInfo, Logger.LogWarning);
        if (nativeInputHost == null)
        {
            ReportV5Input(InputAdmission.NoBridge);
            return;
        }
        bool enabled;
        try { enabled = V5EnableActions() == 1; }
        catch (EntryPointNotFoundException) { enabled = false; }
        if (!enabled)
        {
            Logger.LogWarning("NATIVE_INPUT_DISABLED reason=missing_v5_controller_source");
            ShutdownNativeInputHost("v5_actions_unavailable");
            ReportV5Input(InputAdmission.NoActions);
            return;
        }
        ReportV5Input(InputAdmission.Enabled);
        openXrInputSource = source;
        // V5 forwards controller actions only. Use the same profile and comfort
        // policy and explicitly refuse features that require other capabilities.
        if (inputOptions.Poses) Logger.LogWarning("NATIVE_INPUT_SIXDOF_DISABLED route=v5 reason=missing_pose_feed");
        if (inputOptions.Haptics) Logger.LogWarning("NATIVE_INPUT_HAPTICS_DISABLED route=v5 reason=missing_haptics_output");
        AttachInputControllers("v5", null);
    }

    void TickV5NativeInputHost()
    {
        if (openXrInputSource == null || nativeInputHost == null || !nativeInputHost.Active) return;
        var expected = v5.Transport.Current;
        bool focused = v5.Submitting && !stopXR && isActiveAndEnabled && Application.isFocused;
        ActionPair snap = default;
        TickActionSource(focused && V5ReadActions(ref expected, out snap) == 1, snap, focused);
    }
}
#endif
