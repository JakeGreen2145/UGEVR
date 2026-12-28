using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public class AssetBundle : Object
    {
        internal static bool Unsupported, Reject;
        public static AssetBundle LoadFromMemory(byte[] bytes) =>
            Reject ? throw new InvalidOperationException("incompatible bundle") :
                bytes.Length > 8 && bytes[0] == 'U' ? new AssetBundle() : null;
        public T LoadAsset<T>(string name) where T : Object =>
            new Shader { isSupported = !Unsupported } as T;
        public void Unload(bool all) {}
    }

    public class Mesh : Object
    {
        public Vector3[] vertices;
        public int[] triangles;
    }

    public static partial class SystemInfo
    {
        public static bool usesReversedZBuffer;
        public static GraphicsDeviceType graphicsDeviceType;
    }

    public partial class Camera
    {
        internal CommandBuffer[] Attached = new CommandBuffer[3];
        internal bool ThrowOnGBuffer;
        public void AddCommandBuffer(CameraEvent stage, CommandBuffer commands)
        {
            Attached[(int)stage] = commands;
            if (ThrowOnGBuffer && stage == CameraEvent.BeforeGBuffer) throw new InvalidOperationException();
        }
        public void RemoveCommandBuffer(CameraEvent stage, CommandBuffer commands)
        {
            if (Attached[(int)stage] == commands) Attached[(int)stage] = null;
        }
        internal bool Clean => Attached[0] == null && Attached[1] == null && Attached[2] == null;
    }
}

namespace UnityEngine.Rendering
{
    public enum TextureDimension { Tex2D, Tex2DArray }
    public enum CameraEvent { BeforeDepthTexture, BeforeGBuffer, BeforeForwardOpaque }
    public enum GraphicsDeviceType { Null, Direct3D11 }
    public partial class CommandBuffer : IDisposable
    {
        public string name;
        public Mesh Mesh;
        public Material Material;
        public IntPtr Callback;
        public int EventId;
        public bool Disposed;
        public void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int submesh, int pass)
        {
            Mesh = mesh;
            Material = material;
        }
        partial void ClearShadowOps();
        public void Clear() { Mesh = null; Callback = IntPtr.Zero; ClearShadowOps(); }
        public void Dispose() { Disposed = true; }
    }
}

static class HiddenAreaMeshChecks
{
    sealed class Runtime
    {
        internal int Queries, Copies;
        internal ulong Version = 1;
        internal bool Empty, Race;
        static readonly float[] Triangle = { -1, 1, -.75f, .5f, -1, .25f };
        internal int Read(int eye, IntPtr output, int capacity, out int count, out ulong generation)
        {
            generation = Version;
            count = Empty ? 0 : 3;
            if (output == IntPtr.Zero) { ++Queries; return 1; }
            if (capacity != count) return 0;
            ++Copies;
            if (Race) ++generation;
            Marshal.Copy(Triangle, 0, output, 6);
            return 1;
        }
    }

    internal static void Run(Action<bool,string> check)
    {
        var passes = new HiddenAreaSrp.DepthPasses();
        var forward = new object();
        var deferred = new object();
        passes.Track(forward, true);
        passes.Track(deferred, true);
        check(!passes.Take(new object()) && passes.Take(deferred) && !passes.Take(deferred),
            "Only matching depth passes execute once, independent of order");
        passes.Track(forward, false);
        check(!passes.Take(forward), "A pooled pass reassigned to another camera loses eye ownership");
        passes.Track(forward, true);
        passes = default;
        check(!passes.Take(forward), "Culled depth passes expire with the eye");

        var runtime = new Runtime();
        var target = new RenderTexture();
        var camera = new Camera { targetTexture = target };
        var disabled = new HiddenAreaMeshPass(runtime.Read, false);
        using (disabled.Begin(camera, target, 0)) check(camera.Clean && runtime.Queries == 0, "mask opt-out");
        disabled.Dispose();
        var pass = new HiddenAreaMeshPass(runtime.Read, true);
        using (pass.Begin(camera, new RenderTexture(), 0)) check(camera.Clean, "wrong target");
        target.depth = 0;
        using (pass.Begin(camera, target, 0)) check(camera.Clean && runtime.Queries == 0, "missing depth");
        target.depth = 24;
        SystemInfo.usesReversedZBuffer = true;
        var vrs = new D3D11VrsCamera();
        var features = new StereoDrawFeatures(pass, vrs);
        CommandBuffer initial = null;
        try
        {
            using (features.Begin(camera, target, 0, default))
            {
                initial = camera.Attached[0];
                check(initial != null && initial == camera.Attached[1] && initial == camera.Attached[2], "all built-in stages");
                var v = initial.Mesh.vertices;
                check(v.Length == 3 && v[0].x == -1 && v[0].y == 1 && v[1].x == -.75f && v[1].y == .5f &&
                    v[2].z == 1 && initial.Mesh.triangles[2] == 2, "clip XY and reversed depth");
                var commands = new CommandBuffer();
                pass.Record(new Camera { targetTexture = target }, commands);
                camera.targetTexture = null;
                pass.Record(camera, commands);
                check(commands.Mesh == null, "SRP rejects other cameras and targets");
                camera.targetTexture = target;
                pass.Record(camera, commands);
                check(commands.Mesh == initial.Mesh, "SRP records active eye");
                throw new ApplicationException();
            }
        }
        catch (ApplicationException) {}
        check(camera.Clean, "render exception detaches all events");
        var desktop = new CommandBuffer();
        pass.Record(camera, desktop);
        check(desktop.Mesh == null, "no SRP draw outside eye");
        for (int i = 0; i < 32; i++) using (features.Begin(camera, target, i & 1, default)) {}
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) using (features.Begin(camera, target, i & 1, default)) {}
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        check(allocated == 0 && runtime.Copies == 2 && runtime.Queries == 10033, "zero allocation and one upload per eye");
        vrs.FailBegin = true;
        bool failed = false;
        try { using (features.Begin(camera, target, 0, default)) {} }
        catch (ApplicationException) { failed = true; }
        check(failed && camera.Clean, "A failed shading setup detaches the hidden-area pass");
        SystemInfo.usesReversedZBuffer = false;
        ++runtime.Version;
        CommandBuffer replacement;
        using (pass.Begin(camera, target, 0))
        {
            replacement = camera.Attached[0];
            check(initial.Disposed && initial.Mesh.Destroyed && replacement.Mesh.vertices[0].z == 0 &&
                runtime.Copies == 3, "new generation retires previous mesh and uses standard depth");
        }
        runtime.Empty = true;
        ++runtime.Version;
        using (pass.Begin(camera, target, 0)) check(camera.Clean && replacement.Disposed, "empty mask retires old mesh");
        runtime.Empty = false;
        runtime.Race = true;
        ++runtime.Version;
        using (pass.Begin(camera, target, 0)) check(camera.Clean, "generation changed between reads");
        runtime.Race = false;
        using (pass.Begin(camera, target, 0))
        {
            var current = camera.Attached[0];
            pass.Dispose();
            check(camera.Clean && current.Disposed && current.Mesh.Destroyed && current.Material.Destroyed &&
                current.Material.shader.Destroyed, "teardown while attached");
        }
        using (pass.Begin(camera, target, 0))
        {
            bool refused = false;
            try { pass.RebindPipeline(RenderPipelineKind.HighDefinition, true); }
            catch (InvalidOperationException) { refused = true; }
            check(refused && !camera.Clean, "Pipeline changes cannot interrupt an active mask lease");
        }
        pass.RebindPipeline(RenderPipelineKind.CustomSrp, false);
        int queries = runtime.Queries;
        using (pass.Begin(camera, target, 0)) check(camera.Clean && runtime.Queries == queries, "Unsupported pipeline suspends mask reads");
        pass.RebindPipeline(RenderPipelineKind.BuiltIn, true);
        using (pass.Begin(camera, target, 0)) check(!camera.Clean, "Mask resumes on the replacement pipeline");
        pass.Dispose();
        camera.ThrowOnGBuffer = true;
        using (pass.Begin(camera, target, 0)) check(camera.Clean, "partial attachment rolls back");
        pass.Dispose();
        camera.ThrowOnGBuffer = false;
        AssetBundle.Unsupported = true;
        int failures = 0;
        using (var unavailable = new HiddenAreaMeshPass(runtime.Read, true, message =>
        {
            ++failures;
            check(message == "HIDDEN_AREA active=False reason=shader_unavailable", "shader failure diagnostic");
        }))
        {
            using (unavailable.Begin(camera, target, 0)) check(camera.Clean, "unsupported shader skips prefill");
            using (unavailable.Begin(camera, target, 1)) check(failures == 1, "shader failure logged once");
        }

        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        SystemInfo.usesReversedZBuffer = true;
        // Inspect the actual route without loading either native runtime.
        var type = typeof(HiddenAreaMeshPass);
        var prepare = type.GetField("prepareNative", BindingFlags.Instance | BindingFlags.NonPublic);
        using (var xr = new HiddenAreaMeshPass(true, true))
        using (var vr = new HiddenAreaMeshPass(false, true))
            check(prepare.GetValue(xr) is Delegate xrPrepare && prepare.GetValue(vr) is Delegate vrPrepare &&
                xrPrepare.Method != vrPrepare.Method, "OpenXR has its own native fallback");
        foreach (var name in new[] { "UgevrGetHiddenAreaRenderEventFunc", "UgevrPrepareHiddenAreaD3D11" })
            check(Array.Exists(type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic), method =>
            {
                var import = method.GetCustomAttribute<DllImportAttribute>();
                return import?.Value == "UGEVR.OpenXR.dll" && import.EntryPoint == name &&
                    import.CallingConvention == CallingConvention.Cdecl;
            }), "OpenXR D3D11 import " + name);

        var callback = new IntPtr(123);
        int logs = 0, preparations = 0, copies = runtime.Copies;
        string diagnostic = null;
        AssetBundle.Reject = true;
        using (var fallback = new HiddenAreaMeshPass(runtime.Read, true,
            message => { ++logs; diagnostic = message; },
            (eye, reversed) => { ++preparations; return reversed == 1 ? callback : IntPtr.Zero; }))
        {
            var commands = new CommandBuffer();
            using (fallback.Begin(camera, target, 0))
            {
                var native = camera.Attached[0];
                fallback.Record(camera, commands);
                check(native != null && native.Mesh == null && native.Callback == callback && native.EventId == 2 &&
                    commands.Callback == callback && commands.EventId == 2, "native fallback records reversed-Z plugin event");
            }
            using (fallback.Begin(camera, target, 1))
                check(camera.Attached[0]?.EventId == 3, "native plugin event encodes right eye");
            for (int i = 0; i < 32; i++) using (fallback.Begin(camera, target, i & 1)) {}
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) using (fallback.Begin(camera, target, i & 1)) {}
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            check(allocated == 0 && preparations == 2 && runtime.Copies == copies && logs == 1 &&
                diagnostic == "HIDDEN_AREA active=True mode=nativeD3D11 eye=0 tris=1",
                "native fallback has one diagnostic and zero steady-state allocation");
        }
        AssetBundle.Reject = false;
        using (var legacy = new HiddenAreaMeshPass(runtime.Read, true, message => diagnostic = message,
            (eye, reversed) => throw new EntryPointNotFoundException()))
        using (legacy.Begin(camera, target, 1))
            check(camera.Clean && diagnostic == "HIDDEN_AREA active=False reason=shader_unavailable",
                "older host missing the native fallback leaves both render paths usable");
        AssetBundle.Unsupported = false;
        using (var managed = new HiddenAreaMeshPass(runtime.Read, true, message => diagnostic = message,
            (eye, reversed) => throw new Exception("native fallback attempted first")))
        using (managed.Begin(camera, target, 0))
            check(camera.Attached[0]?.Mesh != null && diagnostic.Contains("mode=managed"), "managed shader takes priority");
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Null;
    }
}
