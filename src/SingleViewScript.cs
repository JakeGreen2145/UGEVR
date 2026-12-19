using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // A per-build opt-in for one projection writer on the selected camera.
    internal sealed class SingleViewScript
    {
        const string Option = "-ugevrSingleViewScript";
        readonly string name;
        readonly Guid module;
        bool active, lost;

        SingleViewScript(string name, Guid module)
        {
            this.name = name;
            this.module = module;
        }

        internal static SingleViewScript Parse(string[] args)
        {
            SingleViewScript request = null;
            bool openXR = false;
            for (int i = 1; i < args.Length; ++i)
            {
                string arg = args[i];
                if (arg.StartsWith("-ugevrOpenXR", StringComparison.OrdinalIgnoreCase)) openXR = true;
                if (!arg.StartsWith(Option, StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = arg.Substring(Option.Length).Split('@');
                if (request != null || parts.Length != 2 || parts[0].Length < 2 || parts[0][0] != '=')
                    throw new ArgumentException("Use " + Option + "=Namespace.Type@module-guid once.");
                Guid id = new Guid(parts[1]);
                if (id == Guid.Empty) throw new ArgumentException("A specific script module ID is required.");
                request = new SingleViewScript(parts[0].Substring(1), id);
            }
            if (openXR && request != null) throw new NotSupportedException(Option + " requires OpenVR.");
            return request;
        }

        internal void RequireRoute(bool preset, bool stack, bool overlays, bool pipeline, bool temporal)
        {
            if (preset || stack || overlays || pipeline || temporal || !ViewmodelPass.BuiltIn)
                throw new NotSupportedException(Option + " requires one Built-in OpenVR camera without presets, overlay capture or temporal adapters.");
        }

        static void CheckShape(Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var callback = type.GetMethod("OnPreCull", flags);
            if (type.BaseType != typeof(MonoBehaviour) || callback == null || callback.IsGenericMethod ||
                callback.GetParameters().Length != 0 || callback.ReturnType != typeof(void))
                throw new NotSupportedException("Expected a direct MonoBehaviour with void OnPreCull().");
            foreach (string method in new[]{"OnEnable","OnDisable","OnRenderImage","OnPreRender","OnPostRender","OnRenderObject","OnWillRenderObject"})
                if (type.GetMethod(method, flags) != null)
                    throw new NotSupportedException("Cannot isolate a projection writer that also declares " + method + ".");
        }

        internal Draw Begin(Camera camera)
        {
            if (active || lost || camera == null || !ViewmodelPass.BuiltIn)
                throw new InvalidOperationException("Single-view script scope unavailable.");
            MonoBehaviour target = null;
            foreach (var candidate in camera.GetComponents<MonoBehaviour>())
            {
                if (candidate == null) continue;
                var type = candidate.GetType();
                if (type.FullName != name || type.Module.ModuleVersionId != module) continue;
                if (target != null) throw new InvalidOperationException("Ambiguous single-view script.");
                CheckShape(type);
                target = candidate;
            }
            if (target == null) throw new InvalidOperationException("Single-view script or module mismatch on selected camera.");
            var draw = new Draw(this, camera, target);
            active = true;
            try { draw.Apply(); return draw; }
            catch { draw.Dispose(); throw; }
        }

        internal sealed class Draw : IDisposable
        {
            readonly SingleViewScript owner;
            readonly Camera camera;
            readonly MonoBehaviour target;
            readonly Matrix4x4 projection;
            bool changed, disposed, mismatch;
            int callbacks;

            internal Draw(SingleViewScript owner, Camera camera, MonoBehaviour target)
            {
                this.owner = owner;
                this.camera = camera;
                this.target = target;
                projection = camera.projectionMatrix;
            }

            internal void Apply()
            {
                changed = target.enabled;
                if (changed) target.enabled = false;
                if (!Matches()) throw new InvalidOperationException("Cannot isolate the projection writer.");
                Camera.onPreRender += Observe;
            }

            bool Matches()
            {
                if (camera == null || target == null || target.enabled || !ViewmodelPass.BuiltIn) return false;
                var actual = camera.projectionMatrix;
                for (int i = 0; i < 16; ++i) if (actual[i] != projection[i]) return false;
                return true;
            }

            void Observe(Camera rendering)
            {
                if (rendering == null || rendering != camera) return;
                ++callbacks;
                try { mismatch |= !Matches(); }
                catch (Exception) { mismatch = true; }
            }

            internal void Verify()
            {
                if (disposed || mismatch || callbacks != 1 || !Matches())
                {
                    owner.lost = true;
                    throw new InvalidOperationException("Single-view script ownership or eye projection changed.");
                }
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                Camera.onPreRender -= Observe;
                try
                {
                    if (target == null || target.enabled) owner.lost = true;
                    else if (changed) target.enabled = true;
                }
                finally { owner.active = false; }
            }
        }
    }
}
