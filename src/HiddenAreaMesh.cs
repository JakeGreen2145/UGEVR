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
        internal enum Pipeline { BuiltIn, Universal, HighDefinition }
        internal delegate int Reader(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);
        [DllImport("UnityVRRenderBridge.dll", EntryPoint="UgevrReadHiddenAreaMesh", CallingConvention=CallingConvention.Cdecl)]
        static extern int OpenVr(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);
        [DllImport("UGEVR.OpenXR.dll", EntryPoint="UgevrReadHiddenAreaMesh", CallingConvention=CallingConvention.Cdecl)]
        static extern int OpenXr(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);

        sealed class Eye
        {
            internal ulong Generation;
            internal Mesh Mesh;
            internal CommandBuffer Commands;

            internal void Clear()
            {
                Generation = 0;
                if (Commands != null) Commands.Dispose();
                Commands = null;
                if (Mesh) Object.Destroy(Mesh);
                Mesh = null;
            }
        }

        readonly Eye[] eyes = { new Eye(), new Eye() };
        readonly Reader read;
        readonly bool enabled;
        Material material;
        Shader shader;
        bool failed;
        HiddenAreaSrp srp;
        Eye active;
        Camera camera;
        RenderTexture target;
        int attached;
        static readonly CameraEvent[] Events = {
            CameraEvent.BeforeDepthTexture, CameraEvent.BeforeGBuffer, CameraEvent.BeforeForwardOpaque
        };

        internal HiddenAreaMeshPass(bool openXr, bool enabled)
            : this(openXr ? new Reader(OpenXr) : new Reader(OpenVr), enabled) {}

        internal HiddenAreaMeshPass(Reader read, bool enabled)
        {
            this.read = read;
            this.enabled = enabled;
        }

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

        unsafe bool Prepare(Eye eye, int index)
        {
            int count;
            ulong version;
            if (read(index, IntPtr.Zero, 0, out count, out version) != 1 || version == 0) return false;
            if (version == eye.Generation) return eye.Mesh && material;
            eye.Clear();
            if (count <= 0 || count > 65532 || count % 3 != 0)
            {
                eye.Generation = version;
                return false;
            }
            var xy = new float[count * 2];
            fixed (float* p = xy)
            {
                int written;
                ulong current;
                if (read(index, (IntPtr)p, count, out written, out current) != 1 ||
                    current != version || written != count) return false;
            }
            eye.Generation = version;
            var vertices = new Vector3[count];
            var indices = new int[count];
            float z = SystemInfo.usesReversedZBuffer ? 1f : 0f;
            for (int i = 0; i < count; ++i)
            {
                float x = xy[i * 2], y = xy[i * 2 + 1];
                if (!(Math.Abs(x) < float.PositiveInfinity && Math.Abs(y) < float.PositiveInfinity)) return false;
                vertices[i] = new Vector3(x, y, z);
                indices[i] = i;
            }
            if (!material && !CreateMaterial()) { Dispose(); failed = true; return false; }
            eye.Mesh = new Mesh();
            eye.Mesh.hideFlags = HideFlags.HideAndDontSave;
            eye.Mesh.vertices = vertices;
            eye.Mesh.triangles = indices;
            eye.Commands = new CommandBuffer();
            eye.Commands.name = "UGEVR hidden area depth";
            eye.Commands.DrawMesh(eye.Mesh, Matrix4x4.identity, material, 0, 0);
            return true;
        }

        internal struct Scope : IDisposable
        {
            readonly HiddenAreaMeshPass owner;
            internal Scope(HiddenAreaMeshPass owner) { this.owner = owner; }
            public void Dispose() { if (owner != null) owner.End(); }
        }

        internal Scope Begin(Camera rendering, RenderTexture expected, int index, Pipeline pipeline = Pipeline.BuiltIn)
        {
            if (!enabled || failed || active != null || (uint)index > 1) return default(Scope);
            try
            {
                if (!rendering || !expected || rendering.targetTexture != expected || !expected.IsCreated() ||
                    expected.depth <= 0 || expected.dimension != TextureDimension.Tex2D ||
                    (pipeline == Pipeline.BuiltIn && !ViewmodelPass.BuiltIn) ||
                    !Prepare(eyes[index], index)) return default(Scope);
                active = eyes[index];
                camera = rendering;
                target = expected;
                if (pipeline == Pipeline.BuiltIn)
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
                return new Scope(this);
            }
            catch (Exception)
            {
                Dispose();
                failed = true;
                return default(Scope);
            }
        }

        internal void Record(Camera rendering, CommandBuffer commands)
        {
            if (active != null && rendering && rendering == camera && target && rendering.targetTexture == target &&
                target.IsCreated() && target.depth > 0 && active.Mesh && material)
                commands.DrawMesh(active.Mesh, Matrix4x4.identity, material, 0, 0);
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
            failed = false;
        }
    }
}
