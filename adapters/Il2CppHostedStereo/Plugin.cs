using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;
using UnityEngine.Rendering;
using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

internal static class ViewmodelPass
{
    internal static bool BuiltIn => GraphicsSettings.currentRenderPipeline == null;
}

// Il2CppSystem.IDisposable is distinct from the host's System.IDisposable.
internal sealed class HostedCommands : IDisposable
{
    internal readonly CommandBuffer Buffer = new CommandBuffer();
    public void Dispose() => Buffer.Dispose();
}

[BepInPlugin("org.ugevr.hostedstereo", "Hosted Stereo", "1.0.0")]
[BepInProcess("HostedCamera.exe")]
public sealed class StereoPlugin : BasePlugin
{
    static bool attempted;
    internal static StereoRun Run;
    static Observer observer;

    public override void Load()
    {
        if (attempted) return;
        attempted = true;
        void Report(string text) => Log.LogInfo("HOST_STEREO " + text);
        if (!string.Equals(Environment.GetEnvironmentVariable("UGEVR_HOSTED_STEREO"),
                           Paths.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            Report("inactive=opt_in_required");
            return;
        }
        try
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("UGEVR_HOSTED_PLAYER")) ||
                !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                Application.unityVersion != "2019.4.31f1" || Application.productName != "Desktop Color Chart")
                throw new InvalidOperationException("wrong player or concurrent camera probe");
            Run = new StereoRun(Report);
            observer = AddComponent<Observer>();
            if (!observer) throw new InvalidOperationException("component registration");
        }
        catch (Exception e)
        {
            Report("failed=start " + e);
            Run = null;
        }
    }

    internal static void Tick()
    {
        var run = Run;
        if (run == null || !run.Tick()) return;
        Run = null;
        if (observer) UnityEngine.Object.Destroy(observer);
        observer = null;
    }

    public override bool Unload() => Run == null;
}

public sealed class Observer : MonoBehaviour
{
    public Observer(IntPtr pointer) : base(pointer) { }
    public void LateUpdate() => StereoPlugin.Tick();
    public void OnDisable() => StereoPlugin.Run?.Interrupted();
    public void OnApplicationQuit() => StereoPlugin.Run?.Interrupted();
}

internal sealed class StereoRun
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr GetModuleHandleW(string name);
    [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeBind(IntPtr texture);
    [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeRead(out ulong submitted, out ulong valid, out ulong time, out int failure);

    readonly int thread = Environment.CurrentManagedThreadId;
    readonly Action<string> report;
    OpenXRBuiltInOwner owner;
    Camera desktop;
    Transform square;
    Vector3 original;
    RenderTexture bootstrap;
    Matrix4x4 projection, view, culling;
    Rect rect;
    int mask, passes, pairs, drains;
    bool stopping, failed, busy, blocked;

    internal StereoRun(Action<string> log) => report = log;
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static void VerifyFile(string path, string hash)
    {
        Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == hash,
            "wrong binary " + Path.GetFileName(path));
    }

    bool Exclusive() => !stopping && Environment.CurrentManagedThreadId == thread &&
        GetModuleHandleW("openvr_api.dll") == IntPtr.Zero &&
        QualitySettings.activeColorSpace == ColorSpace.Linear && desktop && Camera.main == desktop;

    void Start()
    {
        desktop = Camera.main;
        Check(Exclusive() && ViewmodelPass.BuiltIn &&
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "requires exclusive Linear Built-in D3D11");
        square = GameObject.Find("White square").transform;
        original = square.position;
        Check(original.Equals(new Vector3(0, 0, .4f)), "marker position");
        projection = desktop.projectionMatrix;
        view = desktop.worldToCameraMatrix;
        culling = desktop.cullingMatrix;
        rect = desktop.rect;
        mask = desktop.cullingMask;
        VerifyDesktop();

        // Resolve only our staged binaries. Retain the module handles for the
        // lifetime of the injected type, including uncertain render shutdown.
        var assembly = typeof(StereoRun).Assembly;
        var folder = Path.GetDirectoryName(assembly.Location);
        string loader = Path.Combine(folder, "openxr_loader.dll");
        string hostPath = Path.Combine(folder, "UGEVR.OpenXR.dll");
        string interop = Path.Combine(Paths.GameRootPath, "BepInEx", "interop");
        VerifyFile(Path.Combine(interop, "UnityEngine.CoreModule.dll"), Pins.Core);
        VerifyFile(Path.Combine(interop, "Il2Cppmscorlib.dll"), Pins.Corlib);
        VerifyFile(loader, Pins.Loader);
        VerifyFile(hostPath, Pins.Host);
        Check(GetModuleHandleW("openxr_loader.dll") == IntPtr.Zero &&
              GetModuleHandleW("UGEVR.OpenXR.dll") == IntPtr.Zero, "existing XR modules");
        var probe = NativeLibrary.Load(loader);
        var host = NativeLibrary.Load(hostPath);
        NativeLibrary.SetDllImportResolver(assembly, (name, _, _) => name switch
        {
            "openxr_loader.dll" => probe,
            "UGEVR.OpenXR.dll" => host,
            _ => IntPtr.Zero
        });
        bootstrap = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        Check(bootstrap.Create() && !bootstrap.sRGB && ProbeBind(bootstrap.GetNativeTexturePtr()) == 1, "ProbeBind");
        owner = new OpenXRBuiltInOwner(loader, Exclusive, 1, true);
        report("bound=Linear D3D11 Built-in format=28 openvr=absent");
    }

    void VerifyDesktop()
    {
        Check(desktop && desktop.enabled && Camera.main == desktop && !desktop.targetTexture &&
            desktop.transform.position.Equals(Vector3.zero) && desktop.transform.rotation.Equals(Quaternion.identity) &&
            desktop.projectionMatrix.Equals(projection) && desktop.worldToCameraMatrix.Equals(view) &&
            desktop.cullingMatrix.Equals(culling) && desktop.rect.Equals(rect) && desktop.cullingMask == mask &&
            desktop.clearFlags == CameraClearFlags.SolidColor && desktop.backgroundColor.Equals(Color.black) &&
            !desktop.allowHDR && !desktop.allowMSAA && desktop.nearClipPlane == .05f && desktop.farClipPlane == 10 &&
            square && square.position.Equals(original), "desktop changed");
    }

    void Advance()
    {
        Check(++passes <= 320, "projection timeout");
        if (owner == null) Start();
        VerifyDesktop();
        if (pairs == 8)
        {
            if (!owner.Read(out var status)) return;
            Check(status.State != Host.Phase.Failed, "host " + status);
            if (status.Finished < 9) return;
            Check(status.Finished == 9 && status.LastOutcome == Host.Outcome.Submitted, "completion " + status);
            stopping = true;
            return;
        }
        var active = RenderTexture.active;
        OpenXRD3D11Scheduler.Pass pass;
        try
        {
            square.position = new Vector3((pairs * 4 - 14) * .4f / 128, 0, .4f);
            pass = owner.Pump(desktop);
        }
        finally
        {
            square.position = original;
        }
        Check(RenderTexture.active == active, "active texture changed");
        VerifyDesktop();
        Check(pass != OpenXRD3D11Scheduler.Pass.Skipped, "eye validation refused");
        if (pass != OpenXRD3D11Scheduler.Pass.Submitted) return;
        ++pairs;
        var frame = owner.LastScheduled;
        Check(frame.Generation == 1 && frame.Number == (ulong)pairs + 1 &&
              frame.DisplayTime == pairs * 11111111L, "prediction identity");
        report($"pair={pairs} generation={frame.Generation} frame={frame.Number} time={frame.DisplayTime} restored=yes");
    }

    void Fail(string message)
    {
        if (!failed) report("failed=" + message);
        failed = stopping = true;
    }

    internal void Interrupted()
    {
        Fail("interrupted before drain");
        if (!busy && !blocked && Environment.CurrentManagedThreadId == thread) Tick();
    }

    internal bool Tick()
    {
        if (busy || blocked || Environment.CurrentManagedThreadId != thread) return false;
        busy = true;
        try
        {
            if (!stopping)
            {
                try { Advance(); }
                catch (Exception error) { Fail(error.ToString()); }
                return false;
            }
            if (owner != null)
            {
                if (!owner.TryDrain())
                {
                    Check(++drains < 120, "drain timeout");
                    return false;
                }
                Check(owner.Read(out var s), "missing final status");
                report($"cleanup {s} color={s.DestroyColor} space={s.DestroySpace} session={s.DestroySession} instance={s.DestroyInstance}");
                Check(s.State == Host.Phase.Drained && s.Tick == 10 && s.Finished == 10 &&
                    s.Failure == int.MinValue && s.DestroyColor == 0 && s.DestroySpace == 0 &&
                    s.DestroySession == 0 && s.DestroyInstance == 0, "teardown");
                Check(ProbeRead(out var submitted, out var valid, out var time, out var error) == 1, "ProbeRead");
                report($"submitted={submitted} valid={valid} time={time} error={error}");
                Check(submitted == 8 && valid == 8 && time == 88888888 && error == 0, "stereo pixels");
                VerifyDesktop();
                Check(GetModuleHandleW("openvr_api.dll") == IntPtr.Zero, "OpenVR conflict");
            }
            if (bootstrap) { bootstrap.Release(); UnityEngine.Object.Destroy(bootstrap); }
            if (!failed) report($"restored=yes drained=yes openvr=absent passes={passes}");
            return true;
        }
        catch (Exception error)
        {
            blocked = true;
            report("cleanup_failed=" + error);
            return false;
        }
        finally { busy = false; }
    }
}
