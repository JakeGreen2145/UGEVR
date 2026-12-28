using System;
using UnityEngine;

namespace Ugevr
{
    // One startup request, with a fresh camera and tracking scale for each pair.
    internal sealed class EyeFarClipLimit
    {
        const string Option = EyeClipLimit.FarOption;
        internal readonly float Meters;
        readonly Camera.CameraCallback observeCallback;
        Camera pairCamera;
        ulong currentPairId;
        float pairOriginal, pairFar, pairNear;
        Matrix4x4 pairExpected;
        bool pairWrote, pairWatching, pairMismatch, pairDisposed = true;
        int pairCallbacks;
        bool active, lost;

        EyeFarClipLimit(float meters)
        {
            Meters = meters;
            observeCallback = Observe;
        }

        internal static EyeFarClipLimit Parse(string[] args)
        {
            EyeFarClipLimit request = null;
            bool unsupportedXR = false;
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("-ugevrOpenXR", StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(arg, "-ugevrOpenXR", StringComparison.OrdinalIgnoreCase)) unsupportedXR = true;
                if (!arg.StartsWith(Option, StringComparison.OrdinalIgnoreCase)) continue;
                string value = arg.StartsWith(Option + "=", StringComparison.OrdinalIgnoreCase)
                    ? arg.Substring(Option.Length + 1) : "";
                if (request != null) throw new ArgumentException("Use " + Option + " only once.");
                request = new EyeFarClipLimit(EyeClipLimit.ParseFar(value));
            }
            if (request != null && unsupportedXR) throw new NotSupportedException(Option + " requires OpenVR or OpenXR D3D11.");
            return request;
        }

        internal void RequireRoute(bool preset, bool stack, bool overlays, bool pipelineAdapter, bool temporalAdapter)
        {
            if (preset || stack || overlays || pipelineAdapter || temporalAdapter || !ViewmodelPass.BuiltIn)
                throw new NotSupportedException(Option + " requires one Built-in OpenVR camera without presets, stacks, overlay capture, pipeline or temporal adapters.");
        }

        internal Pair Begin(Camera camera, double unitsPerMeter)
        {
            if (active || lost || camera == null || !ViewmodelPass.BuiltIn)
                throw new InvalidOperationException(Option + " cannot borrow this scene camera.");
            float limit = (float)(Meters * unitsPerMeter);
            float original = camera.farClipPlane;
            float nearClip = camera.nearClipPlane;
            if (!(limit > 0 && limit <= float.MaxValue && original > nearClip &&
                  original <= float.MaxValue && nearClip > 0))
                throw new InvalidOperationException("Invalid camera clip range or scaled far limit.");
            ulong id = ++currentPairId;
            pairCamera = camera;
            pairOriginal = original;
            pairFar = Math.Min(original, limit);
            pairNear = 0;
            pairWrote = pairWatching = pairMismatch = pairDisposed = false;
            pairCallbacks = 0;
            active = true;
            return new Pair(this, id);
        }

        void ProjectPair(ulong id, StereoOptics.Eye eye)
        {
            if (id != currentPairId || pairDisposed || pairWatching || !ViewmodelPass.BuiltIn)
                throw new InvalidOperationException("Invalid scene far clip sequence.");
            CheckFar();
            if (pairNear == 0) pairNear = pairCamera.nearClipPlane;
            if (pairCamera.nearClipPlane != pairNear || !(pairNear > 0 && pairNear < pairFar))
                throw new InvalidOperationException("The eye near plane changed or reaches the far limit.");
            pairExpected = EyeCameraProjection.Projection(eye, pairNear, pairFar);
            for (int i = 0; i < 16; ++i)
                if (float.IsNaN(pairExpected[i]) || float.IsInfinity(pairExpected[i]))
                    throw new InvalidOperationException("Non-finite capped eye projection.");
            if (!(pairExpected[2,2] < -1 && pairExpected[2,3] < 0))
                throw new InvalidOperationException("The eye projection cannot represent a finite far plane.");
            if (!pairWrote && pairFar < pairOriginal)
            {
                pairWrote = true;
                pairCamera.farClipPlane = pairFar;
                CheckFar();
            }
            pairCamera.projectionMatrix = pairExpected;
            if (!Matches()) throw new InvalidOperationException("Camera rejected the capped eye projection.");
            pairCallbacks = 0;
            pairMismatch = false;
            Camera.onPreRender += observeCallback;
            pairWatching = true;
        }

        void CheckFar()
        {
            if (pairCamera != null && pairCamera.farClipPlane == (pairWrote ? pairFar : pairOriginal)) return;
            lost = true;
            throw new InvalidOperationException("Scene camera or far clip ownership changed.");
        }

        bool Matches()
        {
            CheckFar();
            if (pairCamera.nearClipPlane != pairNear) return false;
            var actual = pairCamera.projectionMatrix;
            for (int i = 0; i < 16; ++i)
                if (actual[i] != pairExpected[i]) return false;
            return true;
        }

        void Observe(Camera rendering)
        {
            if (!pairWatching || rendering != pairCamera || rendering == null) return;
            ++pairCallbacks;
            try { pairMismatch |= !Matches(); }
            catch (Exception) { pairMismatch = true; }
        }

        void StopWatching()
        {
            if (pairWatching) Camera.onPreRender -= observeCallback;
            pairWatching = false;
        }

        void VerifyPair(ulong id)
        {
            if (id != currentPairId || !pairWatching) throw new InvalidOperationException("No far clip draw to verify.");
            StopWatching();
            if (!Matches() || pairCallbacks != 1 || pairMismatch)
                throw new InvalidOperationException("Eye far clip or projection could not be verified during the scene draw.");
        }

        void DisposePair(ulong id)
        {
            if (pairDisposed || id != currentPairId) return;
            pairDisposed = true;
            try
            {
                StopWatching();
                CheckFar();
                if (!pairWrote || lost) return;
                pairCamera.farClipPlane = pairOriginal;
                pairWrote = false;
                CheckFar();
            }
            catch { lost = true; throw; }
            finally
            {
                pairCamera = null;
                active = false;
            }
        }

        internal struct Pair : IDisposable
        {
            readonly EyeFarClipLimit owner;
            readonly ulong id;

            internal Pair(EyeFarClipLimit owner, ulong id)
            {
                this.owner = owner;
                this.id = id;
            }

            internal float Original { get { return owner != null && id == owner.currentPairId ? owner.pairOriginal : 0f; } }
            internal float Effective { get { return owner != null && id == owner.currentPairId ? owner.pairFar : 0f; } }

            // The optional near override has already run. Use the same asymmetric
            // projection builder as the default route, including its clip checks.
            internal void Project(StereoOptics.Eye eye)
            {
                if (owner != null) owner.ProjectPair(id, eye);
            }

            internal void Verify()
            {
                if (owner != null) owner.VerifyPair(id);
            }

            public void Dispose()
            {
                if (owner != null) owner.DisposePair(id);
            }
        }
    }
}
