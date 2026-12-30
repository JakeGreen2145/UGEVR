#if UGEVR_UNITY55
using System;

namespace UnityEngine
{
    // Only the pre-5.6 reference set lacks these public members. The compiler
    // emits ordinary static calls. The game assemblies remain untouched.
    internal static class Unity55
    {
        extension(Application)
        {
            public static bool isFocused => Ugevr.PlayerWindowFocus.Current;
        }

#if UGEVR_UNITY54
        // Check once during opt-in, before the first borrowed camera pass.
        internal static void RequireTemporalProjection(Type cameraType, bool separateHistory)
        {
            var baseline = cameraType.GetProperty("nonJitteredProjectionMatrix");
            if (baseline == null || baseline.PropertyType != typeof(Matrix4x4) ||
                baseline.GetGetMethod() == null || baseline.GetSetMethod() == null)
                throw new NotSupportedException("This player cannot preserve a non-jittered projection.");
            if (!separateHistory) return;
            var transparent = cameraType.GetProperty("useJitteredProjectionMatrixForTransparentRendering");
            if (transparent == null || transparent.PropertyType != typeof(bool) ||
                transparent.GetGetMethod() == null || transparent.GetSetMethod() == null)
                throw new NotSupportedException("This player cannot isolate transparent temporal history.");
        }

        // The instance property takes precedence when the reference assembly provides it.
        extension(Canvas canvas)
        {
            public Canvas rootCanvas => canvas.isRootCanvas ? canvas : null;
        }
#endif

        extension(Camera camera)
        {
#if UGEVR_UNITY54
            // Some 5.4 patches provide a real baseline. Instance members take
            // precedence over extensions, so only a missing API reaches these.
            public Matrix4x4 nonJitteredProjectionMatrix
            {
                get => throw new NotSupportedException("This player cannot measure desktop jitter.");
                set => throw new NotSupportedException("This player cannot restore desktop jitter.");
            }

            public bool useJitteredProjectionMatrixForTransparentRendering
            {
                get => throw new NotSupportedException("This player cannot isolate temporal history.");
                set => throw new NotSupportedException("This player cannot restore temporal history.");
            }
#endif
            public bool allowHDR { get => camera.hdr; set => camera.hdr = value; }

            public bool allowMSAA
            {
                get
                {
                    var target = camera.targetTexture;
                    return target ? target.antiAliasing > 1 : QualitySettings.antiAliasing > 1;
                }
            }
        }

        extension(LineRenderer line)
        {
#if UGEVR_UNITY54
            public int positionCount { set => line.SetVertexCount(value); }
#else
            public int positionCount { set => line.numPositions = value; }
#endif
        }

        public static void SetPositionAndRotation(this Transform target, Vector3 position, Quaternion rotation)
        {
            target.position = position;
            target.rotation = rotation;
        }

        // Unity before 5.6 has no per-camera override. Our UI passes own the target,
        // so require its sample count instead of mutating global quality.
        internal static void RequireSingleSample(RenderTexture target)
        {
            if (!target || target.antiAliasing != 1)
                throw new InvalidOperationException("Unity before 5.6 requires a single-sample UI target.");
        }
    }
}
#endif
