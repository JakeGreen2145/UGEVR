using System;
using System.Runtime.InteropServices;
#if UGEVR_OPENXR_DEPTH
using UnityEngine;
using UnityEngine.Rendering;
#endif

namespace Ugevr
{
#if UGEVR_OPENXR_DEPTH
    // Globals can outlive a camera and even point at a recycled temporary.
    // Require a fresh publication inside this one observed camera render.
    internal sealed class OpenXRSrpMotion
    {
        static readonly int motion = Shader.PropertyToID("_MotionVectorTexture");
        static readonly int cameraMotion = Shader.PropertyToID("_CameraMotionVectorsTexture");
        readonly Camera[] history = new Camera[2];
        Texture savedMotion, savedCameraMotion;
        bool saved;

        internal bool Begin()
        {
            try
            {
                savedMotion = Shader.GetGlobalTexture(motion);
                savedCameraMotion = Shader.GetGlobalTexture(cameraMotion);
                saved = true;
                Shader.SetGlobalTexture(motion, null);
                Shader.SetGlobalTexture(cameraMotion, null);
                return !Shader.GetGlobalTexture(motion) && !Shader.GetGlobalTexture(cameraMotion);
            }
            catch (Exception) { return false; }
        }

        internal void Restore()
        {
            if (!saved) return;
            saved = false;
            try { Shader.SetGlobalTexture(motion, savedMotion); }
            finally { Shader.SetGlobalTexture(cameraMotion, savedCameraMotion); }
            savedMotion = savedCameraMotion = null;
        }

        internal static RenderTexture FreshVectors(RenderTexture target)
        {
            var first = Shader.GetGlobalTexture(motion);
            var second = Shader.GetGlobalTexture(cameraMotion);
            if (first && second && first != second) return null;
            var vectors = (first ? first : second) as RenderTexture;
            if (!vectors || !vectors.IsCreated() || vectors == target || vectors.useMipMap ||
                vectors.dimension != TextureDimension.Tex2D || vectors.antiAliasing != 1 ||
                vectors.width != target.width || vectors.height != target.height ||
                (vectors.format != RenderTextureFormat.RGHalf && vectors.format != RenderTextureFormat.RGFloat))
                return null;
            return vectors;
        }

        internal bool Capture(OpenXRD3D11Scheduler scheduler, CommandBuffer commands, int index,
            Camera source, Camera rendered, RenderTexture target, Matrix4x4 projection)
        {
            try
            {
                const DepthTextureMode required = DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                if (!rendered || rendered == source || rendered.enabled || rendered == history[1-index] ||
                    (rendered.depthTextureMode & required) != required ||
                    !UnityValue.Same(rendered.nonJitteredProjectionMatrix, projection) ||
                    !scheduler.DepthClipsMatch(rendered)) return false;
                if (history[index] != rendered) scheduler.RestartWarpHistory();
                history[index] = rendered;

                var vectors = FreshVectors(target);
                if (!vectors) return false;

                // Bind the same DSV cleared by PrepareSrpDepth. The render
                // thread checks its identity against the submitted eye and
                // copies motion before the next camera can reuse the texture.
                commands.Clear();
                commands.SetRenderTarget(vectors, target);
                scheduler.RecordWarp(commands, index);
                Graphics.ExecuteCommandBuffer(commands);
                return true;
            }
            catch (Exception) { return false; }
        }
    }
#endif

    [StructLayout(LayoutKind.Sequential)]
    internal struct WarpSample
    {
        internal float Qx, Qy, Qz, Qw, X, Y, Z;
        internal uint Continuity;
    }

    internal sealed class OpenXRSpaceWarp
    {
        RigidPose previous;
        long selection;
        int frame;
        Position center;
        Orientation rotation;
        double units;
        CameraOffset offset;

        internal const string AutoSettingToken = "Auto";

        internal static bool Enabled(bool configured, string value)
        {
            if (String.IsNullOrEmpty(value)) return configured;
            return value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        // Tri-state resolver: envOverride > configured > Auto (frameArm64).
        // Unrecognized non-empty values fail closed to false.
        internal static bool Resolve(string configured, string envOverride, bool frameArm64)
        {
            bool resolved;
            if (TryResolveSetting(envOverride, frameArm64, out resolved)) return resolved;
            if (TryResolveSetting(configured, frameArm64, out resolved)) return resolved;
            return frameArm64;
        }

        static bool TryResolveSetting(string raw, bool autoValue, out bool resolved)
        {
            resolved = false;
            if (String.IsNullOrEmpty(raw)) return false;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0) return false;
            if (String.Equals(trimmed, AutoSettingToken, StringComparison.OrdinalIgnoreCase))
            {
                resolved = autoValue;
                return true;
            }
            if (trimmed == "1" ||
                String.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
            {
                resolved = true;
                return true;
            }
            if (trimmed == "0" ||
                String.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
            {
                resolved = false;
                return true;
            }
            // Fail closed on unrecognized explicit values.
            resolved = false;
            return true;
        }

        // Evaluate the same transform as the rendered eyes at LOCAL identity.
        // This retains the calibrated pivot and removes all physical HMD motion.
        internal WarpSample Sample(RigidPose anchor, TrackingOrigin origin, double scale,
            bool tilt, long camera, int unityFrame, bool playing)
        {
            if (!playing || camera <= 0)
            {
                selection = 0;
                return default(WarpSample);
            }
            var identity = new RigidPose(new Position(), Orientation.Identity);
            var current = TrackingMath.ComposeEye(anchor, identity, identity, origin, scale, tilt);
            var result = new WarpSample { Continuity = 1, Qw = 1 };
            if (selection == camera && unityFrame == frame + 1 && units == scale &&
                offset == origin.Offset && center.X == origin.Center.X && center.Y == origin.Center.Y &&
                center.Z == origin.Center.Z && rotation.X == origin.Rotation.X && rotation.Y == origin.Rotation.Y &&
                rotation.Z == origin.Rotation.Z && rotation.W == origin.Rotation.W)
            {
                // inverse(previous) * current, in metres, then reflect Z.
                var inverse = previous.Rotation.Inverse();
                var q = inverse * current.Rotation;
                var t = inverse.Rotate((current.Position - previous.Position) * (1 / scale));
                double sign = q.W < 0 ? -1 : 1;
                result = new WarpSample {
                    Continuity = 2,
                    Qx = (float)(-q.X * sign), Qy = (float)(-q.Y * sign),
                    Qz = (float)(q.Z * sign), Qw = (float)(q.W * sign),
                    X = (float)t.X, Y = (float)t.Y, Z = (float)-t.Z
                };
            }
            previous = current;
            selection = camera;
            frame = unityFrame;
            offset = origin.Offset;
            center = origin.Center;
            rotation = origin.Rotation;
            units = scale;
            return result;
        }
    }
}
