#if UGEVR_V5_MONO
using System;
using System.IO;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    // This standalone build never falls through to another runtime.
    bool v5Selected;
    V5Lease v5;
    NativeInputV5ControllerSource v5InputSource;
    int v5CleanupTicks;
    static V5Lease retainedV5;

    [System.Runtime.InteropServices.DllImport("UgevrV5Transport")]
    static extern IntPtr V5AcquireVrsDevice();

    void ProbeV5Vrs()
    {
        if (FoveatedRenderingConfig.Resolve(foveatedRendering, true) == FoveatedRenderingPreset.Off) return;
        IntPtr device = IntPtr.Zero;
        try
        {
            device = V5AcquireVrsDevice();
            var host = D3D12FoveatedVrsRuntimeHost.TryStartConfigured(foveatedRendering,
                new D3D12FoveatedVrsPrerequisites { D3D12Device = device }, null, null, msg => Logger.LogWarning(msg));
            if (host == null) return;
            // Unity 2019's IUnityGraphicsD3D12v5 exposes ExecuteCommandList for
            // copies. Shading state on a separate list cannot affect scene draws.
            host.TryShutdown("scene_command_list_unavailable");
            Logger.LogWarning("D3D12_VRS_DISABLED reason=unity_v5_scene_command_list_unavailable tier2=1");
        }
        catch (Exception error) { Logger.LogWarning("D3D12_VRS_DISABLED reason=" + error.Message); }
        finally { if (device != IntPtr.Zero) System.Runtime.InteropServices.Marshal.Release(device); }
    }

    sealed class V5Lease
    {
        internal readonly V5RenderTransport Transport;
        readonly EngineCallbacks.OpenXRReservation reservation = new EngineCallbacks.OpenXRReservation();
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

        RenderTexture Allocate(int w, int h)
        {
            if (w <= 0 || h <= 0 || w > SystemInfo.maxTextureSize || h > SystemInfo.maxTextureSize)
                throw new InvalidOperationException("Unsupported runtime eye extent.");
            var target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try
            {
                target.hideFlags = HideFlags.HideAndDontSave;
                target.useMipMap = false;
                target.antiAliasing = Transport.Resolve4x ? 4 : 1;
                if (Transport.Resolve4x)
                {
                    // Unity 2019 has no per-descriptor sample count query.
                    // Check the created eyes and native resolve support below.
                    if (SystemInfo.supportsMultisampledTextures <= 0)
                        throw new NotSupportedException("V5 requires multisampled textures.");
                    target.bindTextureMS = true;
                }
                if (!target.Create() || target.width != w || target.height != h ||
                    !V5StereoCamera.MatchesEye(target, Transport.Resolve4x) || target.GetNativeTexturePtr() == IntPtr.Zero)
                    throw new InvalidOperationException("Invalid linear RGBA8 eye texture.");
                return target;
            }
            catch { Destroy(target); throw; }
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
                    delegate(RenderTexture target) { if (target.IsCreated()) target.Release(); Destroy(target); },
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

        internal bool Close()
        {
            if (Closed) return true;
            if (selection != null) { selection.Dispose(); selection = null; }
            if (Started && !(eyes == null ? Transport.Stop() : eyes.Stop())) return false;
            reservation.Release();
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

    bool TryV5Mono()
    {
        openXRRequested = v5Selected = true;
        try
        {
            bool resolve4x;
            int scaleMilli;
            var path = V5MonoOptions.Loader(Environment.GetCommandLineArgs(), out resolve4x, out scaleMilli);
            if (path == null) { stopXR = true; return true; }
            var plugin = Path.Combine(Application.dataPath, "Plugins/x86_64/UgevrV5Transport.dll");
            if (retainedV5 != null || retainedXR != null || !OwnsOpenXR() || !String.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")) || !String.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY")))
                throw new InvalidOperationException("Standalone V5 requires exclusive runtime ownership.");
            if (Application.isEditor || Application.platform != RuntimePlatform.WindowsPlayer || IntPtr.Size != 8 ||
                Type.GetType("Mono.Runtime") == null || Application.unityVersion != "2019.4.31f1")
                throw new NotSupportedException("Requires Unity 2019.4.31f1 x64 Mono Built-in linear D3D12.");
            if (!File.Exists(path) || !File.Exists(plugin)) throw new FileNotFoundException("Missing V5 plugin or explicit loader.");
            RequireV5Ownership();
            if (Config.Bind("Rendering", "RuntimePacing", true,
                "Release desktop VSync and frame cap during V5 stereo submission.").Value)
                runtimePacing = new RuntimePacing(0, () => Application.targetFrameRate,
                    value => Application.targetFrameRate = value, () => QualitySettings.vSyncCount,
                    value => QualitySettings.vSyncCount = value);
            desktopSuppression = DesktopRenderSuppression.Bind((section, key, fallback, description) =>
                Config.Bind(section, key, fallback, description).Value);
            InitializeSrpCoordinator();
            InitializeV5NativeInputHost();
            v5 = retainedV5 = new V5Lease(path, resolve4x, scaleMilli, srpCoordinator);
            v5.Start(desktopSuppression);
            if (desktopSuppression != null) StartCoroutine(RestoreV5DesktopAtEndOfFrame());
            Logger.LogInfo(resolve4x ? "UGEVR_V5_MONO starting 4x MSAA" : "UGEVR_V5_MONO starting");
        }
        catch (Exception error)
        {
            Logger.LogError("UGEVR_V5_MONO refused " + error);
            StopV5Mono();
        }
        return true;
    }

    // Restore before game Update scripts run. Update and PumpV5Mono also
    // cover frames where Unity skips WaitForEndOfFrame.
    System.Collections.IEnumerator RestoreV5DesktopAtEndOfFrame()
    {
        var end = new WaitForEndOfFrame();
        while (!stopXR)
        {
            yield return end;
            RestoreV5Desktop();
        }
    }

    void RestoreV5Desktop()
    {
        try { desktopSuppression?.BeforeUpdate(); }
        catch (Exception error) { Logger.LogError(error); StopV5Mono(); }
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
        if (v5 == null || pumpingXR || drainingXR) return;
        if (stopXR) { if (v5CleanupTicks < 60) StopV5Mono(); return; }
        pumpingXR = true;
        try
        {
            desktopSuppression?.BeforeUpdate();
            if (runtimePacing != null && runtimePacing.Observe())
                Logger.LogWarning("V5 runtime pacing yielded to a game edit.");
            RequireV5Ownership();
            var selected = SelectCamera();
            var previous = v5.Revision;
            // V5Lease only captures stillOwned when creating its V5CameraBinding.
            // Keep closure creation in a separate method so C# does not hoist a
            // display class into PumpV5Mono on steady-state frames.
            bool retired = v5.Tick(selected, previous != 0 ? null : CreateV5OwnershipCheck(selected));
            if (retired) ObserveVrPair(v5.LastRetired.Frame.DisplayTime);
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
        catch (Exception error)
        {
            stopXR = true;
            Logger.LogError("UGEVR_V5_MONO failed " + error);
        }
        finally { pumpingXR = false; if (stopXR) StopV5Mono(); }
    }

    void StopV5Mono()
    {
        stopXR = true;
        DisposePerformancePresets();
        RestoreDesktopSuppressionSafely();
        ReleasePacing();
        ShutdownNativeInputHost("v5_mono_stop");
        v5InputSource = null;
        if (v5 == null || pumpingXR || drainingXR) return;
        drainingXR = true;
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
                    return;
                }
                if (v5CleanupTicks > 1 && isActiveAndEnabled) break;
                if (attempt < 2) FlushOpenXR();
            }
            if (v5CleanupTicks == 1) Logger.LogWarning("UGEVR_V5_MONO retirement pending");
            if (v5CleanupTicks == 60) Logger.LogError("UGEVR_V5_MONO retained after retirement timeout");
        }
        catch (Exception error) { Logger.LogError("UGEVR_V5_MONO retained " + error); }
        finally { drainingXR = false; }
    }

    void InitializeV5NativeInputHost()
    {
        if (nativeInputHost != null) return;
        string configured = Config.Bind("Input", "NativeInputRouting", "disabled",
            "Opt-in universal native VR input fallback routing (disabled|gamepad|kbm|hybrid). Overridden by UGEVR_NATIVE_INPUT_ROUTING. Off by default.").Value;
        var routing = NativeInputRoutingConfig.Resolve(configured);
        if (!routing.Enabled) return;
        // Probe for a future/external UgevrV5Transport::V5ReadActions provider once
        // at startup. Current in-repo V5RenderTransport.cpp does not export
        // V5ReadActions, so TryStartHost refuses cleanly with a diagnostic until
        // native V5 action polling is implemented.
        var reader = new V5TransportControllerSnapshotReader();
        var candidateSource = new NativeInputV5ControllerSource(reader.ProbeAvailable() ? reader : null);
        nativeInputHost = NativeInputV5ControllerSource.TryStartHost(
            routing,
            candidateSource,
            null,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
        v5InputSource = nativeInputHost != null ? candidateSource : null;
    }

    void TickV5NativeInputHost()
    {
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        bool activeFocused = !stopXR && isActiveAndEnabled && Application.isFocused;
        nativeInputHost.Tick(Time.unscaledDeltaTime, activeFocused, NativeInputSixDofFlags.None);
    }
}
#endif
