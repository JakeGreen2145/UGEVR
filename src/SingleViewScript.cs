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
        Type validatedType;
        SingleViewScript second;
        Camera drawCamera;
        MonoBehaviour drawTarget, drawOther;
        Matrix4x4 drawProjection;
        ulong currentDrawId;
        bool drawChanged, drawChangedOther, drawDisposed = true, drawMismatch, observing;
        int drawCallbacks;
        bool active, lost;

        SingleViewScript(string name, Guid module)
        {
            this.name = name;
            this.module = module;
            observeCallback = ObserveActive;
        }

        void ObserveActive(Camera rendering)
        {
            if (!observing || rendering == null || rendering != drawCamera) return;
            ++drawCallbacks;
            try { drawMismatch |= !MatchesDraw(); }
            catch (Exception) { drawMismatch = true; }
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
                if (type != validatedType)
                {
                    if (type.FullName != name || type.Module.ModuleVersionId != module) continue;
                    CheckShape(type);
                }
                if (target != null) throw new InvalidOperationException("Ambiguous single-view script.");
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
            var projection = camera.projectionMatrix;
            ulong id = ++currentDrawId;
            drawCamera = camera;
            drawTarget = first;
            drawOther = secondTarget;
            drawProjection = projection;
            drawChanged = drawChangedOther = drawDisposed = drawMismatch = observing = false;
            drawCallbacks = 0;
            active = true;
            var handle = new Draw(this, id);
            try { ApplyDraw(); return handle; }
            catch { DisposeDraw(id); throw; }
        }

        void ApplyDraw()
        {
            drawChanged = drawTarget.enabled;
            if (drawChanged) drawTarget.enabled = false;
            if (second != null)
            {
                drawChangedOther = drawOther.enabled;
                if (drawChangedOther) drawOther.enabled = false;
            }
            if (!MatchesDraw()) throw new InvalidOperationException("Cannot isolate the camera scripts.");
            observing = true;
            Camera.onPreRender += observeCallback;
        }

        bool MatchesDraw()
        {
            if (drawCamera == null || drawTarget == null || drawTarget.enabled || !ViewmodelPass.BuiltIn) return false;
            if (second != null && (drawOther == null || drawOther.enabled)) return false;
            return UnityValue.ExactFiniteMatrixEqual(drawCamera.projectionMatrix, drawProjection);
        }

        void VerifyDraw(ulong id)
        {
            if (id != currentDrawId)
                throw new InvalidOperationException("Single-view script ownership or eye projection changed.");
            if (drawDisposed || drawMismatch || drawCallbacks != 1 || !MatchesDraw())
            {
                lost = true;
                throw new InvalidOperationException("Single-view script ownership or eye projection changed.");
            }
        }

        void RestoreScript(MonoBehaviour script, bool owned)
        {
            if (script == null || script.enabled) lost = true;
            else if (owned) script.enabled = true;
        }

        void DisposeDraw(ulong id)
        {
            if (drawDisposed || id != currentDrawId) return;
            drawDisposed = true;
            if (observing)
            {
                observing = false;
                Camera.onPreRender -= observeCallback;
            }
            var target = drawTarget;
            var other = drawOther;
            bool changed = drawChanged;
            bool changedOther = drawChangedOther;
            drawCamera = null;
            drawTarget = null;
            drawOther = null;
            try
            {
                try { if (second != null) RestoreScript(other, changedOther); }
                finally { RestoreScript(target, changed); }
            }
            finally
            {
                active = false;
            }
        }

        internal struct Draw : IDisposable
        {
            readonly SingleViewScript owner;
            readonly ulong id;

            internal Draw(SingleViewScript owner, ulong id)
            {
                this.owner = owner;
                this.id = id;
            }

            internal void Verify()
            {
                if (owner != null) owner.VerifyDraw(id);
            }

            public void Dispose()
            {
                if (owner != null) owner.DisposeDraw(id);
            }
        }
    }
}
