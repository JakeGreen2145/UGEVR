using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Ugevr
{
    internal sealed class HiddenAreaMeshPass : IDisposable
    {
        internal delegate int Reader(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);
        [DllImport("UnityVRRenderBridge.dll", EntryPoint="UgevrReadHiddenAreaMesh", CallingConvention=CallingConvention.Cdecl)]
        static extern int OpenVr(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);
        [DllImport("UGEVR.OpenXR.dll", EntryPoint="UgevrReadHiddenAreaMesh", CallingConvention=CallingConvention.Cdecl)]
        static extern int OpenXr(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);
        [DllImport("UnityVRRenderBridge.dll", CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr UgevrGetHiddenAreaRenderEventFunc();
        [DllImport("UnityVRRenderBridge.dll", CallingConvention=CallingConvention.Cdecl)]
        static extern int UgevrPrepareHiddenAreaD3D11(int eye, int reversedZ);
        [DllImport("UGEVR.OpenXR.dll", EntryPoint="UgevrGetHiddenAreaRenderEventFunc", CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr OpenXrRenderEvent();
        [DllImport("UGEVR.OpenXR.dll", EntryPoint="UgevrPrepareHiddenAreaD3D11", CallingConvention=CallingConvention.Cdecl)]
        static extern int OpenXrPrepare(int eye, int reversedZ);

        sealed class Eye
        {
            internal ulong Generation;
            internal int TriangleCount;
            internal Mesh Mesh;
            internal CommandBuffer Commands;
            internal IntPtr Callback;
            internal int EventId;
            internal RenderTexture NativeTarget;

            internal void Clear()
            {
                Generation = 0;
                TriangleCount = 0;
                if (Commands != null) Commands.Dispose();
                Commands = null;
                if (Mesh) Object.Destroy(Mesh);
                Mesh = null;
                Callback = IntPtr.Zero;
                EventId = 0;
                NativeTarget = null;
            }
        }

        readonly Eye[] eyes = { new Eye(), new Eye() };
        readonly Reader read;
        RenderPipelineKind pipeline;
        bool enabled;
        readonly Action<string> logInfo;
        internal Action<string> ReportAvailability { get; set; }
        readonly Func<int, int, IntPtr> prepareNative;
        Material material;
        Shader shader;
        bool failed, reported, triedMaterial, managedReady;
        string reportedFailure;
        HiddenAreaSrp srp;
        Eye active;
        Camera camera;
        RenderTexture target;
        int attached;
        static readonly CameraEvent[] Events = {
            CameraEvent.BeforeDepthTexture, CameraEvent.BeforeGBuffer, CameraEvent.BeforeForwardOpaque
        };

        internal HiddenAreaMeshPass(bool openXr, bool enabled, Action<string> logInfo = null, RenderPipelineKind pipeline = RenderPipelineKind.BuiltIn)
            : this(openXr ? new Reader(OpenXr) : new Reader(OpenVr), enabled, logInfo,
                openXr ? new Func<int, int, IntPtr>(PrepareOpenXr) : PrepareNative) { this.pipeline = pipeline; }

        internal HiddenAreaMeshPass(Reader read, bool enabled, Action<string> logInfo = null,
            Func<int, int, IntPtr> prepareNative = null)
        {
            this.read = read;
            this.enabled = enabled;
            this.logInfo = logInfo;
            this.prepareNative = prepareNative;
        }

        // The OpenXR owner and its eye renderer share this instance. Keep the
        // reference stable, but retire all hooks and meshes on asset replacement.
        internal void RebindPipeline(RenderPipelineKind kind, bool requested)
        {
            if (active != null) throw new InvalidOperationException("Cannot replace an active hidden-area pass.");
            Dispose();
            pipeline = kind;
            enabled = requested;
            reported = false;
            reportedFailure = null;
        }

        static IntPtr PrepareNative(int eye, int reversedZ)
        {
            var callback = UgevrGetHiddenAreaRenderEventFunc();
            return callback != IntPtr.Zero && UgevrPrepareHiddenAreaD3D11(eye, reversedZ) == 1
                ? callback : IntPtr.Zero;
        }

        static IntPtr PrepareOpenXr(int eye, int reversedZ)
        {
            var callback = OpenXrRenderEvent();
            return callback != IntPtr.Zero && OpenXrPrepare(eye, reversedZ) == 1
                ? callback : IntPtr.Zero;
        }

#if !UGEVR_NO_DEPTH_CONVENTION
        // Players cannot compile ShaderLab at runtime. Only load our embedded
        // D3D shader, and keep its lifetime independent of the bundle container.
        bool CreateMaterial()
        {
            using (var stream = typeof(HiddenAreaMeshPass).Assembly.GetManifestResourceStream("UGEVR.HiddenArea"))
            {
                if (stream == null) return false;
                var data = new BinaryReader(stream).ReadBytes((int)stream.Length);
                var bundle = AssetBundle.LoadFromMemory(data);
                if (!bundle) return false;
                try { shader = bundle.LoadAsset<Shader>("Assets/HiddenAreaMesh.shader"); }
                finally { bundle.Unload(false); }
            }
            if (!shader || !shader.isSupported) return false;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return material && material.FindPass("HiddenAreaDepth") == 0;
        }
#endif

        bool Stop(string reason)
        {
            Dispose();
            failed = true;
            ReportFailure(reason);
            return false;
        }

        void ReportFailure(string reason)
        {
            if (reportedFailure == reason) return;
            reported = true;
            reportedFailure = reason;
            ReportAvailability?.Invoke(reason);
            logInfo?.Invoke("HIDDEN_AREA active=False reason=" + reason);
        }

        bool Prepare(Eye eye, int index, RenderTexture expected)
        {
#if UGEVR_NO_DEPTH_CONVENTION
            // Neither the shader pass nor the depth convention can be verified.
            return Stop("depth_convention_unavailable");
#else
            int count;
            ulong version;
            if (read(index, IntPtr.Zero, 0, out count, out version) != 1 || version == 0) return false;
            if (version == eye.Generation && (eye.Callback == IntPtr.Zero || ReferenceEquals(eye.NativeTarget, expected)))
                return eye.Commands != null;
            eye.Clear();
            if (count <= 0 || count > 65532 || count % 3 != 0)
            {
                eye.Generation = version;
                // A spectator can suppress the other eye's pass. Check its
                // mask before reporting that the runtime supplied no mesh.
                if ((!reported || reportedFailure == null) && (logInfo != null || ReportAvailability != null) &&
                    read(index ^ 1, IntPtr.Zero, 0, out count, out version) == 1 && version != 0 &&
                    (count <= 0 || count > 65532 || count % 3 != 0))
                    ReportFailure("no_mesh");
                return false;
            }

            if (!triedMaterial)
            {
                triedMaterial = true;
                try { managedReady = CreateMaterial(); }
                catch (Exception) when (prepareNative != null && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11)
                {
                    // Some Unity versions reject the bundle by throwing.
                }
            }
            int reversedZ = SystemInfo.usesReversedZBuffer ? 1 : 0;
            if (managedReady)
            {
                if (!BuildMesh(eye, index, count, version, reversedZ)) return false;
            }
            else
            {
                if (prepareNative == null || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                    return Stop("shader_unavailable");
                try { eye.Callback = prepareNative(index, reversedZ); }
                catch (DllNotFoundException) { return Stop("shader_unavailable"); }
                catch (EntryPointNotFoundException) { return Stop("shader_unavailable"); }
                if (eye.Callback == IntPtr.Zero) return Stop("shader_unavailable");
                eye.EventId = index | (reversedZ << 1);
                eye.NativeTarget = expected;
            }
            eye.Commands = new CommandBuffer { name = "UGEVR hidden area depth" };
            Record(eye, eye.Commands);
            eye.Generation = version;
            eye.TriangleCount = count / 3;
            return true;
#endif
        }

        unsafe bool BuildMesh(Eye eye, int index, int count, ulong version, int reversedZ)
        {
            var xy = new float[count * 2];
            fixed (float* p = xy)
            {
                int written;
                ulong current;
                if (read(index, (IntPtr)p, count, out written, out current) != 1 ||
                    current != version || written != count) return false;
            }
            var vertices = new Vector3[count];
            var indices = new int[count];
            for (int i = 0; i < count; ++i)
            {
                float x = xy[i * 2], y = xy[i * 2 + 1];
                if (!(Math.Abs(x) < float.PositiveInfinity && Math.Abs(y) < float.PositiveInfinity)) return false;
                vertices[i] = new Vector3(x, y, reversedZ);
                indices[i] = i;
            }
            eye.Mesh = new Mesh();
            eye.Mesh.hideFlags = HideFlags.HideAndDontSave;
            eye.Mesh.vertices = vertices;
            eye.Mesh.triangles = indices;
            return true;
        }

        internal struct Scope : IDisposable
        {
            readonly HiddenAreaMeshPass owner;
            internal Scope(HiddenAreaMeshPass owner) { this.owner = owner; }
            public void Dispose() { if (owner != null) owner.End(); }
        }

        internal Scope Begin(Camera rendering, RenderTexture expected, int index)
        {
            if (!enabled || failed || active != null || (uint)index > 1) return default(Scope);
            try
            {
                if (!rendering || !expected || rendering.targetTexture != expected || !expected.IsCreated() ||
#if UGEVR_UNITY53
                    expected.depth <= 0 || !Unity53.Flat(expected) ||
#else
                    expected.depth <= 0 || expected.dimension != TextureDimension.Tex2D ||
#endif
                    (pipeline == RenderPipelineKind.BuiltIn && !ViewmodelPass.BuiltIn) ||
                    !Prepare(eyes[index], index, expected)) return default(Scope);
                active = eyes[index];
                camera = rendering;
                target = expected;
                if (pipeline == RenderPipelineKind.BuiltIn)
                {
                    for (int i = 0; i < Events.Length; ++i)
                    {
                        attached = i + 1;
                        camera.AddCommandBuffer(Events[i], active.Commands);
                    }
                }
                else
                {
                    if (srp == null) srp = new HiddenAreaSrp(pipeline);
                    srp.Begin(this, pipeline);
                }
                activeIndex = index;
                if (attached > 0) ReportActive();
                return new Scope(this);
            }
            catch (NotSupportedException)
            {
                Stop("pipeline_hook_unavailable");
                return default(Scope);
            }
            catch (Exception)
            {
                Stop("exception");
                return default(Scope);
            }
        }

        internal Camera ActiveCamera => camera;
        int activeIndex;

        void ReportActive()
        {
            if (!reported || reportedFailure != null)
            {
                reported = true;
                reportedFailure = null;
                ReportAvailability?.Invoke(null);
                logInfo?.Invoke("HIDDEN_AREA active=True mode=" + (managedReady ? "managed" : "nativeD3D11") +
                    " eye=" + activeIndex + " tris=" + active.TriangleCount);
            }
        }

        internal void Record(Camera rendering, CommandBuffer commands)
        {
            if (active != null && rendering && rendering == camera && target && rendering.targetTexture == target &&
                target.IsCreated() && target.depth > 0)
            {
                Record(active, commands);
                ReportActive();
            }
        }

        void Record(Eye eye, CommandBuffer commands)
        {
            if (eye.Callback != IntPtr.Zero) commands.IssuePluginEvent(eye.Callback, eye.EventId);
            else if (eye.Mesh && material) commands.DrawMesh(eye.Mesh, Matrix4x4.identity, material, 0, 0);
        }

        void End()
        {
            if (srp != null) srp.End();
            while (attached > 0)
            {
                var stage = Events[--attached];
                try { if (camera) camera.RemoveCommandBuffer(stage, active.Commands); }
                catch (Exception)
                {
                    // Even a retained command must be inert on the desktop.
                    failed = true;
                    active.Commands.Clear();
                }
            }
            camera = null;
            target = null;
            active = null;
        }

        public void Dispose()
        {
            End();
            if (srp != null) srp.Dispose();
            srp = null;
            foreach (var eye in eyes) eye.Clear();
            if (material) Object.Destroy(material);
            if (shader) Object.Destroy(shader);
            material = null;
            shader = null;
            triedMaterial = managedReady = false;
            failed = false;
        }
    }
}
