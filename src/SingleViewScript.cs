using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // A per-build opt-in for up to two independent camera callbacks.
    internal sealed class SingleViewScript
    {
        const string Option = "-ugevrSingleViewScript";
        static readonly string[] ForbiddenMethods =
        {
            "OnEnable", "OnDisable", "OnRenderImage", "OnPreRender",
            "OnPostRender", "OnRenderObject", "OnWillRenderObject"
        };
        readonly string name;
        readonly Guid module;
        readonly Camera.CameraCallback observeCallback;
        readonly List<MonoBehaviour> componentScratch = new List<MonoBehaviour>(8);
        readonly Draw reusableDraw;
        Type validatedType;
        SingleViewScript second;
        Draw activeDraw;
        bool active, lost;

        SingleViewScript(string name, Guid module)
        {
            this.name = name;
            this.module = module;
            observeCallback = ObserveActive;
            reusableDraw = new Draw(this);
        }

        void ObserveActive(Camera rendering)
        {
            var draw = activeDraw;
            if (draw != null) draw.Observe(rendering);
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
                if (parts.Length != 2 || parts[0].Length < 2 || parts[0][0] != '=')
                    throw new ArgumentException("Use " + Option + "=Namespace.Type@module-guid.");
                Guid id = new Guid(parts[1]);
                if (id == Guid.Empty) throw new ArgumentException("A specific script module ID is required.");
                var pin = new SingleViewScript(parts[0].Substring(1), id);
                if (request == null) request = pin;
                else if (request.second != null || (request.module == id && request.name == pin.name))
                    throw new ArgumentException("Select at most two distinct single-view scripts.");
                else request.second = pin;
            }
            if (openXR && request != null) throw new NotSupportedException(Option + " requires OpenVR.");
            return request;
        }

        internal void RequireRoute(bool preset, bool stack, bool overlays, bool pipeline, bool temporal)
        {
            if (preset || stack || overlays || pipeline || temporal || !ViewmodelPass.BuiltIn)
                throw new NotSupportedException(Option + " requires one Built-in OpenVR camera without presets, overlay capture or temporal adapters.");
        }

        void CheckShape(Type type)
        {
            if (validatedType == type) return;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var callback = type.GetMethod("OnPreCull", flags);
            if (type.BaseType != typeof(MonoBehaviour) || callback == null || callback.IsGenericMethod ||
                callback.GetParameters().Length != 0 || callback.ReturnType != typeof(void))
                throw new NotSupportedException("Expected a direct MonoBehaviour with void OnPreCull().");
            for (int i = 0; i < ForbiddenMethods.Length; ++i)
                if (type.GetMethod(ForbiddenMethods[i], flags) != null)
                    throw new NotSupportedException("Cannot isolate a camera script that also declares " + ForbiddenMethods[i] + ".");
            validatedType = type;
        }

        MonoBehaviour Resolve(List<MonoBehaviour> components)
        {
            MonoBehaviour target = null;
            for (int i = 0; i < components.Count; ++i)
            {
                var candidate = components[i];
                if (candidate == null) continue;
                var type = candidate.GetType();
                if (type.FullName != name || type.Module.ModuleVersionId != module) continue;
                if (target != null) throw new InvalidOperationException("Ambiguous single-view script.");
                CheckShape(type);
                target = candidate;
            }
            if (target == null) throw new InvalidOperationException("Single-view script or module mismatch on selected camera.");
            return target;
        }

        internal Draw Begin(Camera camera)
        {
            if (active || lost || camera == null || !ViewmodelPass.BuiltIn)
                throw new InvalidOperationException("Single-view script scope unavailable.");
            MonoBehaviour first, secondTarget;
            componentScratch.Clear();
            try
            {
                camera.GetComponents<MonoBehaviour>(componentScratch);
                first = Resolve(componentScratch);
                secondTarget = second == null ? null : second.Resolve(componentScratch);
            }
            finally { componentScratch.Clear(); }
            reusableDraw.Reset(camera, first, secondTarget);
            active = true;
            try { reusableDraw.Apply(); return reusableDraw; }
            catch { reusableDraw.Dispose(); throw; }
        }

        internal sealed class Draw : IDisposable
        {
            readonly SingleViewScript owner;
            Camera camera;
            MonoBehaviour target, other;
            Matrix4x4 projection;
            bool changed, changedOther, disposed, mismatch;
            int callbacks;

            internal Draw(SingleViewScript owner)
            {
                this.owner = owner;
                disposed = true;
            }

            internal void Reset(Camera camera, MonoBehaviour target, MonoBehaviour other)
            {
                this.camera = camera;
                this.target = target;
                this.other = other;
                projection = camera.projectionMatrix;
                changed = changedOther = disposed = mismatch = false;
                callbacks = 0;
            }

            internal void Apply()
            {
                changed = target.enabled;
                if (changed) target.enabled = false;
                if (owner.second != null)
                {
                    changedOther = other.enabled;
                    if (changedOther) other.enabled = false;
                }
                if (!Matches()) throw new InvalidOperationException("Cannot isolate the camera scripts.");
                owner.activeDraw = this;
                Camera.onPreRender += owner.observeCallback;
            }

            bool Matches()
            {
                if (camera == null || target == null || target.enabled || !ViewmodelPass.BuiltIn) return false;
                if (owner.second != null && (other == null || other.enabled)) return false;
                var actual = camera.projectionMatrix;
                for (int i = 0; i < 16; ++i) if (actual[i] != projection[i]) return false;
                return true;
            }

            internal void Observe(Camera rendering)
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

            void Restore(MonoBehaviour script, bool owned)
            {
                if (script == null || script.enabled) owner.lost = true;
                else if (owned) script.enabled = true;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (ReferenceEquals(owner.activeDraw, this))
                {
                    owner.activeDraw = null;
                    Camera.onPreRender -= owner.observeCallback;
                }
                try
                {
                    try { if (owner.second != null) Restore(other, changedOther); }
                    finally { Restore(target, changed); }
                }
                finally
                {
                    camera = null;
                    target = null;
                    other = null;
                    owner.active = false;
                }
            }
        }
    }
}
