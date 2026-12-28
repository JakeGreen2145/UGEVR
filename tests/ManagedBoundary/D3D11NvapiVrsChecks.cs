using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ugevr;
using Preset = Ugevr.FoveatedRenderingPreset;

namespace Ugevr
{
    internal sealed class D3D11VrsCamera : IDisposable
    {
        internal readonly struct Lease : IDisposable
        {
            public void Dispose() { }
        }
        internal bool FailBegin;
        internal Lease Begin(UnityEngine.Camera scene, int index, UnityEngine.Matrix4x4 projection)
        {
            if (FailBegin) throw new ApplicationException("VRS setup failed");
            return default;
        }
        public void Dispose() { }
    }
}

static class D3D11NvapiVrsChecks
{
    internal sealed class Fake : ID3D11NvapiVrsTransport
    {
        public uint Version = 1;
        public int Inits, Calls, Stops;
        public D3D11VrsEye Input;
        public NvVrsStatus Status;
        public bool CleanupPending, Legacy;
        public uint GetAbiVersion() { return Version; }
        public NvVrsStatus Initialize(IntPtr texture, out uint token, out IntPtr callback)
        {
            ++Inits;
            token = 42;
            callback = new IntPtr(3);
            return Status;
        }
        public NvVrsStatus QueueEye(uint token, ref D3D11VrsEye eye, out int ticket)
        {
            if (token != 42) throw new Exception();
            if (Legacy && eye.Version == 2) { ticket = 0; return NvVrsStatus.InvalidInput; }
            Input = eye;
            ticket = ++Calls * 4;
            return Status;
        }
        public void Shutdown(uint token) { if (token == 42) ++Stops; }
        public bool IsCleanupPending() { return CleanupPending; }
    }

    public static void Run(Action<bool, string> check)
    {
        CheckCameraWiring(check);
        foreach (bool d3d12 in new[] { false, true })
        {
            string key = d3d12 ? "UGEVR_D3D12_VRS" : "UGEVR_D3D11_VRS";
            foreach (Preset configured in Enum.GetValues(typeof(Preset)))
            {
                check(FoveatedRenderingConfig.Resolve(configured, d3d12, _ => null) == configured,
                    "Config-only VRS preset " + configured);
                check(FoveatedRenderingConfig.Resolve(configured, d3d12, k => k == key ? "0" : "1") == Preset.Off,
                    "Per-backend disable wins");
                check(FoveatedRenderingConfig.Resolve(configured, d3d12, k => k == key ? "1" : "0") ==
                    (configured == Preset.Off ? Preset.Balanced : configured), "Enable preserves the requested preset");
            }
            check(FoveatedRenderingConfig.Resolve(Preset.Off, d3d12, _ => "invalid") == Preset.Off, "Invalid opt-in");
            check(FoveatedRenderingConfig.Resolve((Preset)99, d3d12, _ => null) == Preset.Off, "Invalid preset");
        }
        check(Marshal.SizeOf<D3D11VrsEye>() == 60 && Marshal.OffsetOf<D3D11VrsEye>("Left").ToInt32() == 28,
            "D3D11 VRS eye ABI layout");
        var fake = new Fake();
        check(D3D11NvapiVrsRuntimeHost.TryStart(Preset.Off, true, null, fake) == null &&
            D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, false, null, fake) == null &&
            fake.Inits == 0, "Off and wrong backend skip native calls");
        int ticket;
        var eye = new D3D11VrsEye { Eye = 1, Width = 2048, Height = 1920, GazeValid = 1, X = 0.2f };
        var texture = new IntPtr(1);
        fake.Version = 2;
        using (var bad = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, null, fake))
            check(!bad.QueueEye(texture, ref eye, out ticket) && !bad.IsAvailable && fake.Inits == 0, "ABI mismatch");
        fake.Version = 1;
        var host = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Performance, true, null, fake);
        check(host.QueueEye(texture, ref eye, out ticket) && ticket == 4 && !host.NeedsTexture &&
            fake.Input.Preset == 3 && fake.Input.Size == 60 && fake.Input.Version == 1 && fake.Input.X == eye.X,
            "Forward preset and gaze");
        check(host.TryApplyTier(SrpFoveationTier.Disabled, 0, 0) &&
            !host.QueueEye(texture, ref eye, out ticket) && fake.Calls == 1, "Suspend suppresses native work");
        check(host.TryApplyTier(SrpFoveationTier.Subtle, 0, 0) && host.QueueEye(IntPtr.Zero, ref eye, out ticket) &&
            fake.Input.Preset == 1 && fake.Inits == 1, "Policy resumes without acquiring a second device");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
            if (!host.QueueEye(IntPtr.Zero, ref eye, out ticket)) throw new Exception();
        check(before == GC.GetAllocatedBytesForCurrentThread(), "Zero-allocation queue");
        fake.Status = NvVrsStatus.DeviceLost;
        check(!host.QueueEye(IntPtr.Zero, ref eye, out ticket) && !host.IsAvailable, "Device removal stops host");
        host.Dispose();
        check(fake.Stops == 1, "Single shutdown");
        string diagnostic = null;
        fake.Status = NvVrsStatus.Unsupported;
        using (var unavailable = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, s => diagnostic = s, fake))
            check(!unavailable.QueueEye(texture, ref eye, out ticket) && diagnostic.Contains("Unsupported") &&
                fake.Stops == 1, "Unsupported GPU has diagnostic and no ownership");
        // Verify pending cleanup retains LastCallback after RestoreFailed / Dispose so render-thread retry can finish.
        fake.Status = NvVrsStatus.Ok;
        fake.CleanupPending = true;
        var restoreFailHost = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, null, fake);
        check(restoreFailHost.QueueEye(texture, ref eye, out ticket) && restoreFailHost.LastCallback == new IntPtr(3),
            "Active host records callback");
        fake.Status = NvVrsStatus.RestoreFailed;
        check(!restoreFailHost.QueueEye(IntPtr.Zero, ref eye, out ticket) && !restoreFailHost.IsAvailable &&
            restoreFailHost.IsCleanupPending && restoreFailHost.LastCallback == new IntPtr(3),
            "RestoreFailed disposes host while preserving LastCallback and IsCleanupPending for render-thread retry");
        fake.CleanupPending = false;
        check(!restoreFailHost.IsCleanupPending, "CleanupPending clears once native renderer completes restore");
    }

    static void CheckCameraWiring(Action<bool, string> check, [CallerFilePath] string fixture = "")
    {
        string source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(fixture), "../../src/D3D11VrsCamera.cs"));
        check(source.Contains("ID3D11VrsSrpDraws draws;") &&
            !source.Contains(" D3D11VrsSrpDraws draws;") &&
            source.Contains("[MethodImpl(MethodImplOptions.NoInlining)]") &&
            source.Contains("static ID3D11VrsSrpDraws CreateSrpDraws() => new D3D11VrsSrpDraws();"),
            "Legacy camera resolves the SRP implementation through the no-inline factory");

        int gbufferRestore = source.IndexOf("camera.AddCommandBuffer(after, end)", StringComparison.Ordinal);
        int lightingRestore = source.IndexOf("camera.AddCommandBuffer(CameraEvent.AfterLighting, end)", StringComparison.Ordinal);
        int gbufferBegin = source.IndexOf("camera.AddCommandBuffer(before, begin)", StringComparison.Ordinal);
        int lightingBegin = source.IndexOf("camera.AddCommandBuffer(CameraEvent.BeforeLighting, begin)", StringComparison.Ordinal);
        check(gbufferRestore >= 0 && gbufferRestore < lightingRestore && lightingRestore < gbufferBegin &&
            gbufferBegin < lightingBegin &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, begin)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.AfterLighting, end)"),
            "Deferred camera registers both restores before either begin and removes both lighting buffers");
    }
}
