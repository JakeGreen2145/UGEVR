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
    static extern IntPtr V5AcquireVrsBinding(out D3D12VrsUnityBinding binding);

    void StartV5Vrs()
    {
        if (resolved.Preset == FoveatedRenderingPreset.Off) return;
        if (v5.Transport.Resolve4x)
        {
            Logger.LogWarning("D3D12_VRS_DISABLED reason=unsupported_msaa_sample_count");
            return;
        }
        IntPtr device = IntPtr.Zero;
        D3D12VrsUnityBinding binding = default;
        try
        {
            device = V5AcquireVrsBinding(out binding);
            v5.VrsHost = D3D12FoveatedVrsRuntimeHost.TryStart(true,
                new D3D12FoveatedVrsPrerequisites { D3D12Device = device, Preset = (uint)resolved.Preset }, null, null, msg => Logger.LogWarning(msg));
            v5.VrsCamera = UnityD3D12VrsCamera.TryCreateHook(v5.VrsHost, ref binding);
            if (v5.VrsCamera == null) return;
            v5.RenderWithVrs = v5.VrsCamera.Render;
            resolved.ReportVrs(true, false);
            Logger.LogInfo("D3D12_VRS_ENABLED route=v5 preset=" + resolved.Preset);
        }
        catch (Exception error) { Logger.LogWarning("D3D12_VRS_DISABLED reason=" + error.Message); }
        finally
        {
            if (binding.Fence != IntPtr.Zero) System.Runtime.InteropServices.Marshal.Release(binding.Fence);
            if (device != IntPtr.Zero) System.Runtime.InteropServices.Marshal.Release(device);
            if (v5.VrsCamera == null) v5.CloseVrs();
        }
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
        internal Func<int, int, EyeTargetSet> SelectTargets;
        internal OpenXRPredictedCamera.PortalDraw Portal;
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
                if (!Transport.Initialized() || !CameraLifetime.DesktopCandidate(camera, Portal != null)) return false;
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
                    CoordinatorHost = coordinatorHost,
                    Portal = Portal,
                    SelectTargets = SelectTargets
                };
                eyes.Bind(width, height);
            }
            if (!ReferenceEquals(selection.Current, camera)) throw new InvalidOperationException("Desktop camera changed.");
            var prior = Transport.Current;
            V5StereoCamera.RenderWithVrs = RenderWithVrs;
            try { if (!eyes.Tick(Continuous)) return false; }
            finally { V5StereoCamera.RenderWithVrs = null; }
            LastRetired = prior;
            ++Pairs;
            deadline = Time.realtimeSinceStartup + 30;
            return true;
        }

        internal D3D12FoveatedVrsRuntimeHost VrsHost;
        internal bool RebindVrs;
        internal UnityD3D12VrsCamera VrsCamera;
        internal Action<Camera, int> RenderWithVrs;

        internal bool CloseVrs()
        {
            RenderWithVrs = null;
            VrsCamera?.Dispose();
            VrsCamera = null;
            if (VrsHost == null) return true;
            if (!VrsHost.Stopped && !VrsHost.TryShutdown("v5_shutdown")) return false;
            VrsHost = null;
            return true;
        }

        internal bool Close()
        {
            if (Closed) return true;
            if (selection != null) { selection.Dispose(); selection = null; }
            if (Started && !(eyes == null ? Transport.Stop() : eyes.Stop())) return false;
            if (!CloseVrs()) return false;
            Closed = true;
            return true;
        }
    }

    void RequireV5Ownership()
    {
        if (!OwnsOpenXR()) throw new InvalidOperationException("V5 ownership lost.");
        resolved.RefreshPipeline(UnityPipelineAccess.GetPipeline);
        V5MonoOptions.RequireRuntime(resolved.Pipeline.IsBuiltIn,
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12,
            QualitySettings.activeColorSpace == ColorSpace.Linear);
    }

    void StartV5Mono()
    {
        var path = resolved.Route.PathToLoader;
        if (path == null) { StopOpenXR(); return; }
        var plugin = Path.Combine(Application.dataPath, "Plugins/x86_64/UgevrV5Transport.dll");
        if (!OwnsOpenXR() || !String.IsNullOrEmpty(resolved.Directory))
            throw new InvalidOperationException("Standalone V5 requires exclusive runtime ownership.");
        if (Application.unityVersion != "2019.4.31f1")
            throw new NotSupportedException("Requires Unity 2019.4.31f1 x64 Mono Built-in linear D3D12.");
        RequireStandalone(path, plugin);
        RequireV5Ownership();
        BindStandalonePresentation();
        resolved.ReportVrs(false, false);
        v5 = retainedV5 = new V5Lease(path, resolved.Route.Resolve4x, resolved.Route.ScaleMilli, srpCoordinator);
        BindPortalMode();
        if (portalMode != null)
        {
            BindTracking();
            BindStereoHud();
            v5.Portal = RenderPredictedPortal;
        }
        v5.SelectTargets = SelectOpenXrTargets;
        v5.Start(desktopSuppression);
        StartFrameServices(InitializeV5NativeInputHost);
        Logger.LogInfo(resolved.Route.Resolve4x ? "UGEVR_V5_MONO starting 4x MSAA" : "UGEVR_V5_MONO starting");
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
            var untimed = default(StereoFrameWork);
            QueueStereoPair(frame.Generation, frame.Number, ref untimed, frame.DisplayTime);
        }
        V5Presentation.AfterTick(runtimePacing, desktopSuppression, retired, v5.Submitting && !stopXR,
            selected, v5.SelectionToken, v5.LastRetired.Frame.Generation);
        TickV5NativeInputHost();
        if (v5.Revision != previous && resolved.Preset != FoveatedRenderingPreset.Off)
        {
            resolved.ReportVrs(false, false);
            v5.RebindVrs = true;
        }
        if (v5.RebindVrs && v5.CloseVrs())
        {
            v5.RebindVrs = false;
            StartV5Vrs();
        }
        if (previous != 0 && v5.Revision != previous)
        {
            frameTimeTracker.ResetVrPairClock();
            DisposePerformancePresets();
            InitializePerformancePresets();
            Logger.LogInfo("UGEVR_V5_MONO rebound revision=" + v5.Revision + " pairs=" + v5.Pairs);
        }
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

    static bool EnableV5Actions()
    {
        try { return V5EnableActions() == 1; }
        catch (EntryPointNotFoundException) { return false; }
    }

    void InitializeV5NativeInputHost()
    {
        if (TryBeginNativeInput("v5_resume_retry", out var routing))
            StartInput(routing, new OpenXrNativeInputControllerSource(), null, null, enableActions: EnableV5Actions);
    }

    void TickV5NativeInputHost()
    {
        if (openXrInputSource == null || !HasActiveInput) return;
        var expected = v5.Transport.Current;
        bool focused = v5.Submitting && !stopXR && isActiveAndEnabled && Application.isFocused;
        ActionPair snap = default;
        TickActionSource(focused && V5ReadActions(ref expected, out snap) == 1, snap, focused);
    }
}
#endif
