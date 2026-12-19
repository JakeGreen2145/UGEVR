#if UGEVR_V5_MONO
using System;
using System.IO;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    // This standalone build never falls through to another runtime.
    bool v5Selected;
    V5Lease v5;
    int v5CleanupTicks;
    static V5Lease retainedV5;

    sealed class V5Lease
    {
        [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int V5Open(string path, out int width, out int height);
        [DllImport("UgevrV5Transport")]
        static extern int V5Connect(IntPtr left, IntPtr right, ulong revision);

        internal readonly V5RenderTransport Transport = new V5RenderTransport(GL.IssuePluginEvent);
        readonly EngineCallbacks.OpenXRReservation reservation = new EngineCallbacks.OpenXRReservation();
        readonly string loader;
        CameraLifetime selection;
        long token;
        RenderTexture left, right;
        V5StereoCamera eyes;
        float deadline;
        internal ulong Pairs;
        internal bool Started, Closed;

        internal V5Lease(string path) { loader = path; }

        internal void Start()
        {
            selection = new CameraLifetime(new RenderActivity());
            deadline = Time.realtimeSinceStartup + 30;
            Started = true;
            Transport.Start();
        }

        static RenderTexture Allocate(int w, int h)
        {
            var target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try
            {
                target.hideFlags = HideFlags.HideAndDontSave;
                target.useMipMap = false;
                target.antiAliasing = 1;
                if (!target.Create() || target.width != w || target.height != h || target.sRGB ||
                    target.format != RenderTextureFormat.ARGB32 || target.GetNativeTexturePtr() == IntPtr.Zero)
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
                if (V5Open(loader, out width, out height) != 1)
                    throw new InvalidOperationException("D3D12 OpenXR loader or stereo negotiation refused.");
                if (width <= 0 || height <= 0 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
                    throw new InvalidOperationException("Unsupported runtime eye extent.");
                left = Allocate(width, height);
                right = Allocate(width, height);
                ulong revision = ((ulong)(uint)left.GetInstanceID() << 32) | (uint)right.GetInstanceID();
                if (!stillOwned() || !selection.Valid(token) ||
                    V5Connect(left.GetNativeTexturePtr(), right.GetNativeTexturePtr(), revision) != 1)
                    throw new InvalidOperationException("V5 D3D12 device or private session refused.");
                eyes = new V5StereoCamera(camera, left, right, revision, new TrackingOrigin(), 1, Transport,
                    delegate { return stillOwned() && selection.Valid(token); });
            }
            if (!ReferenceEquals(selection.Current, camera)) throw new InvalidOperationException("Desktop camera changed.");
            if (!eyes.Tick()) return false;
            ++Pairs;
            deadline = Time.realtimeSinceStartup + 30;
            return true;
        }

        internal bool Close()
        {
            if (Closed) return true;
            if (selection != null) { selection.Dispose(); selection = null; }
            if (Started && !(eyes == null ? Transport.Stop() : eyes.Stop())) return false;
            if (left) { left.Release(); Destroy(left); }
            if (right) { right.Release(); Destroy(right); }
            reservation.Release();
            Closed = true;
            return true;
        }
    }

    bool TryV5Mono()
    {
        openXRRequested = v5Selected = true;
        try
        {
            var path = V5MonoOptions.Loader(Environment.GetCommandLineArgs());
            if (path == null) { stopXR = true; return true; }
            var plugin = Path.Combine(Application.dataPath, "Plugins/x86_64/UgevrV5Transport.dll");
            if (retainedV5 != null || retainedXR != null || !OwnsOpenXR() || !String.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")) || !String.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY")))
                throw new InvalidOperationException("Standalone V5 requires exclusive runtime ownership.");
            if (Application.isEditor || Application.platform != RuntimePlatform.WindowsPlayer || IntPtr.Size != 8 ||
                Type.GetType("Mono.Runtime") == null || Application.unityVersion != "2019.4.31f1" ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 || !ViewmodelPass.BuiltIn ||
                QualitySettings.activeColorSpace != ColorSpace.Linear)
                throw new NotSupportedException("Requires Unity 2019.4.31f1 x64 Mono Built-in linear D3D12.");
            if (!File.Exists(path) || !File.Exists(plugin)) throw new FileNotFoundException("Missing V5 plugin or explicit loader.");
            ExistingXr.RequireInactive();
            v5 = retainedV5 = new V5Lease(path);
            v5.Start();
            Logger.LogInfo("UGEVR_V5_MONO starting");
        }
        catch (Exception error)
        {
            Logger.LogError("UGEVR_V5_MONO refused " + error);
            StopV5Mono();
        }
        return true;
    }

    void PumpV5Mono()
    {
        if (v5 == null || pumpingXR || drainingXR) return;
        if (stopXR) { if (v5CleanupTicks < 60) StopV5Mono(); return; }
        pumpingXR = true;
        try
        {
            ExistingXr.RequireInactive();
            if (!OwnsOpenXR() || !ViewmodelPass.BuiltIn || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                throw new InvalidOperationException("V5 ownership lost.");
            var selected = SelectCamera();
            if (v5.Tick(selected, delegate { return OwnsOpenXR() && ReferenceEquals(SelectCamera(), selected); }) &&
                (v5.Pairs == 1 || v5.Pairs % 48 == 0))
            {
                var id = v5.Transport.Current;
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
}
#endif
