using System;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr.Hosted;

[BepInPlugin("org.ugevr.hostedcamera", "UGEVR Hosted Camera", "1.0.0")]
[BepInProcess("HostedCamera.exe")]
public sealed class Plugin : BasePlugin
{
    static bool attempted;
    static Session session;
    static Observer observer;

    public override void Load()
    {
        if (attempted) return;
        attempted = true;
        void Report(string message) => Log.LogInfo("UGEVR_HOST " + message);
        if (!string.Equals(Environment.GetEnvironmentVariable("UGEVR_HOSTED_PLAYER"),
                           Paths.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            Report("inactive=opt_in_required");
            return;
        }
        try
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                Application.unityVersion != "2019.4.31f1")
            {
                Report("refusal=version_or_platform");
                return;
            }
            session = new Session(Report);
            session.Start(Path.Combine(Path.GetDirectoryName(GetType().Assembly.Location), "UgevrCamera.dll"));
            observer = AddComponent<Observer>();
            if (observer == null) throw new InvalidOperationException("missing_component");
            Report("startup=LateUpdate");
        }
        catch (Exception error)
        {
            Report("refusal=start_" + error);
            Stop();
        }
    }

    internal static void Tick()
    {
        if (session == null) return;
        try { session.Sample(); }
        catch (Exception error)
        {
            session.Report("refusal=sample_" + error);
            Stop();
        }
    }

    internal static void Stop()
    {
        var owner = session;
        if (owner == null || !owner.OnThread) return;
        session = null;
        owner.Dispose();
        // The containing game object belongs to BepInEx.
        var component = observer;
        observer = null;
        if (component != null) UnityEngine.Object.Destroy(component);
    }

    public override bool Unload()
    {
        Stop();
        return session == null;
    }
}

public sealed class Observer : MonoBehaviour
{
    public Observer(IntPtr pointer) : base(pointer) { }
    public void LateUpdate() => Plugin.Tick();
    public void OnDisable() => Plugin.Stop();
    public void OnApplicationQuit() => Plugin.Stop();
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
struct Snapshot
{
    public int sequence, generation, camera, scene, destroyed;
    public float x, y, z, qx, qy, qz, qw;
}

sealed class Session : IDisposable
{
    enum Operation { Start, Publish, Read, Drain }
    enum Status { Ok, AbiMismatch, Drained, Duplicate, Inactive, WrongThread, InvalidSample }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate Status Bridge(Operation op, int size, ref Snapshot sample);

    static readonly int Size = Marshal.SizeOf<Snapshot>();
    readonly int thread = Environment.CurrentManagedThreadId;
    internal bool OnThread => thread == Environment.CurrentManagedThreadId;
    internal readonly Action<string> Report;
    IntPtr library;
    Bridge call;
    bool running;
    Camera retained;
    int sequence, generation, activeScene, cameraScene, cameraId;

    internal Session(Action<string> report) => Report = report;

    internal void Start(string path)
    {
        library = NativeLibrary.Load(path);
        call = Marshal.GetDelegateForFunctionPointer<Bridge>(NativeLibrary.GetExport(library, "UgevrCameraV1"));
        Snapshot empty = default;
        Check(Operation.Start, ref empty);
        running = true;
    }

    void Check(Operation op, ref Snapshot s)
    {
        var status = call(op, Size, ref s);
        if (status != Status.Ok) throw new InvalidOperationException($"{op}_{status}");
    }

    internal void Sample()
    {
        if (!OnThread || !running) throw new InvalidOperationException("inactive_or_wrong_thread");
        bool destroyed = !ReferenceEquals(retained, null) && retained == null;
        var s = new Snapshot { sequence = ++sequence, destroyed = destroyed ? 1 : 0 };
        var current = Camera.main;
        if (current != null && current.isActiveAndEnabled && current.gameObject.scene.isLoaded)
        {
            int active = SceneManager.GetActiveScene().handle;
            s.camera = current.GetInstanceID();
            s.scene = current.gameObject.scene.handle;
            // Managed wrappers may be recreated for the same Unity object.
            if (destroyed || cameraId != s.camera || cameraScene != s.scene || activeScene != active)
                generation++;
            retained = current;
            activeScene = active;
            cameraScene = s.scene;
            var transform = current.transform;
            var p = transform.position;
            var q = transform.rotation;
            s.x = p.x; s.y = p.y; s.z = p.z;
            s.qx = q.x; s.qy = q.y; s.qz = q.z; s.qw = q.w;
        }
        else retained = null;
        cameraId = s.camera;
        s.generation = generation;
        Check(Operation.Publish, ref s);
        Snapshot copy = default;
        Check(Operation.Read, ref copy);
        if (!copy.Equals(s)) throw new InvalidOperationException("readback");
        Report(FormattableString.Invariant($"sample {copy.sequence} {Time.frameCount} {copy.generation} {copy.camera} {copy.scene} {copy.destroyed} {copy.x} {copy.y} {copy.z} {copy.qx} {copy.qy} {copy.qz} {copy.qw}"));
    }

    public void Dispose()
    {
        retained = null;
        if (library == IntPtr.Zero) return;
        try
        {
            if (!running) return;
            running = false;
            Snapshot empty = default;
            var drain = call(Operation.Drain, Size, ref empty);
            var read = call(Operation.Read, Size, ref empty);
            Report($"cleanup={drain} read={read}");
        }
        finally
        {
            NativeLibrary.Free(library);
            library = IntPtr.Zero;
        }
    }
}
