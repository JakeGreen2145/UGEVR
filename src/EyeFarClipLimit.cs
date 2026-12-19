using System;
using System.Globalization;
using UnityEngine;

namespace Ugevr
{
    // One startup request, with a fresh camera and tracking scale for each pair.
    internal sealed class EyeFarClipLimit
    {
        const string Option = "-ugevrEyeFarClipMeters";
        internal readonly float Meters;
        bool active, lost;

        EyeFarClipLimit(float meters) { Meters = meters; }

        internal static EyeFarClipLimit Parse(string[] args)
        {
            EyeFarClipLimit request = null;
            bool openXR = false;
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("-ugevrOpenXR", StringComparison.OrdinalIgnoreCase)) openXR = true;
                if (!arg.StartsWith(Option, StringComparison.OrdinalIgnoreCase)) continue;
                string value = arg.StartsWith(Option + "=", StringComparison.OrdinalIgnoreCase)
                    ? arg.Substring(Option.Length + 1) : "";
                decimal meters;
                if (request != null || value.Length > 12 ||
                    !decimal.TryParse(value, NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out meters) || meters < 1 || meters > 10000)
                    throw new ArgumentException("Use " + Option + "=N once, with a decimal distance from 1 to 10000 meters.");
                request = new EyeFarClipLimit((float)meters);
            }
            if (request != null && openXR) throw new NotSupportedException(Option + " is unavailable with OpenXR.");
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
            var pair = new Pair(this, camera, (float)(Meters * unitsPerMeter));
            active = true;
            return pair;
        }

        internal sealed class Pair : IDisposable
        {
            readonly EyeFarClipLimit owner;
            readonly Camera camera;
            readonly float original, far;
            internal float Original { get { return original; } }
            internal float Effective { get { return far; } }
            float near;
            Matrix4x4 expected;
            bool wrote, watching, mismatch, disposed;
            int callbacks;

            internal Pair(EyeFarClipLimit owner, Camera camera, float limit)
            {
                this.owner = owner;
                this.camera = camera;
                original = camera.farClipPlane;
                if (!(limit > 0 && limit <= float.MaxValue && original > camera.nearClipPlane &&
                      original <= float.MaxValue && camera.nearClipPlane > 0))
                    throw new InvalidOperationException("Invalid camera clip range or scaled far limit.");
                far = Math.Min(original, limit);
            }

            // The optional near override has already run. Use the same asymmetric
            // projection builder as the default route, including its clip checks.
            internal void Project(StereoOptics.Eye eye)
            {
                if (disposed || watching || !ViewmodelPass.BuiltIn)
                    throw new InvalidOperationException("Invalid scene far clip sequence.");
                CheckFar();
                if (near == 0) near = camera.nearClipPlane;
                if (camera.nearClipPlane != near || !(near > 0 && near < far))
                    throw new InvalidOperationException("The eye near plane changed or reaches the far limit.");
                expected = EyeCameraProjection.Projection(eye, near, far);
                for (int i = 0; i < 16; ++i)
                    if (float.IsNaN(expected[i]) || float.IsInfinity(expected[i]))
                        throw new InvalidOperationException("Non-finite capped eye projection.");
                if (!(expected[2,2] < -1 && expected[2,3] < 0))
                    throw new InvalidOperationException("The eye projection cannot represent a finite far plane.");
                if (!wrote && far < original)
                {
                    wrote = true;
                    camera.farClipPlane = far;
                    CheckFar();
                }
                camera.projectionMatrix = expected;
                if (!Matches()) throw new InvalidOperationException("Camera rejected the capped eye projection.");
                callbacks = 0;
                mismatch = false;
                Camera.onPreRender += Observe;
                watching = true;
            }

            void CheckFar()
            {
                if (camera != null && camera.farClipPlane == (wrote ? far : original)) return;
                owner.lost = true;
                throw new InvalidOperationException("Scene camera or far clip ownership changed.");
            }

            bool Matches()
            {
                CheckFar();
                if (camera.nearClipPlane != near) return false;
                var actual = camera.projectionMatrix;
                for (int i = 0; i < 16; ++i)
                    if (actual[i] != expected[i]) return false;
                return true;
            }

            void Observe(Camera rendering)
            {
                if (rendering != camera || rendering == null) return;
                ++callbacks;
                try { mismatch |= !Matches(); }
                catch (Exception) { mismatch = true; }
            }

            void StopWatching()
            {
                if (watching) Camera.onPreRender -= Observe;
                watching = false;
            }

            internal void Verify()
            {
                if (!watching) throw new InvalidOperationException("No far clip draw to verify.");
                StopWatching();
                if (!Matches() || callbacks != 1 || mismatch)
                    throw new InvalidOperationException("Eye far clip or projection could not be verified during the scene draw.");
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                try
                {
                    StopWatching();
                    CheckFar();
                    if (!wrote || owner.lost) return;
                    camera.farClipPlane = original;
                    wrote = false;
                    CheckFar();
                }
                catch { owner.lost = true; throw; }
                finally { owner.active = false; }
            }
        }
    }
}
