using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class FlatDisplayStereo : IDisposable
    {
        readonly Material material;

        internal static bool Supported
        {
            get
            {
                var shader = Shader.Find("Unlit/Texture");
                return shader && shader.isSupported;
            }
        }

        internal FlatDisplayStereo()
        {
            var shader = Shader.Find("Unlit/Texture");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Flat display shader unavailable.");
            material = new Material(shader) { name = "UGEVR Flat Display" };
        }

        internal void Draw(RenderTexture source, RenderTexture[] eyes, StereoOptics optics)
        {
            var previous = RenderTexture.active;
            bool write = GL.sRGBWrite, invert = GL.invertCulling;
            // FlatDisplayCapture preserves the desktop aspect within pixel rounding.
            double halfWidth = .9, halfHeight = halfWidth * source.height / source.width;
            material.mainTexture = source;
            try
            {
                GL.PushMatrix();
                try
                {
                    GL.invertCulling = false;
                    for (int i = 0; i < 2; ++i)
                    {
                        RenderTexture.active = eyes[i];
                        GL.sRGBWrite = eyes[i].sRGB;
                        GL.Clear(true, true, Color.black);
                        DrawEye(optics[i], halfWidth, halfHeight);
                    }
                }
                finally { GL.PopMatrix(); }
            }
            finally
            {
                try { RenderTexture.active = previous; }
                finally
                {
                    try { GL.sRGBWrite = write; }
                    finally
                    {
                        try { GL.invertCulling = invert; }
                        finally { material.mainTexture = null; }
                    }
                }
            }
        }

        void DrawEye(StereoOptics.Eye eye, double halfWidth, double halfHeight)
        {
            var inverse = eye.EyeToHead.Rotation.Inverse();
            var center = inverse.Rotate(new Position(0, 0, 2) - eye.EyeToHead.Position);
            var x = inverse.Rotate(new Position(halfWidth, 0, 0));
            var y = inverse.Rotate(new Position(0, halfHeight, 0));
            GL.modelview = Matrix4x4.identity;
            GL.LoadProjectionMatrix(EyeCameraProjection.Projection(eye, .01f, 100f));
            if (!material.SetPass(0)) throw new InvalidOperationException("Flat display material pass unavailable.");
            GL.Begin(GL.QUADS);
            try
            {
                Vertex(center - x - y, 0, 0);
                Vertex(center - x + y, 0, 1);
                Vertex(center + x + y, 1, 1);
                Vertex(center + x - y, 1, 0);
            }
            finally { GL.End(); }
        }

        static void Vertex(Position p, float u, float v)
        {
            GL.TexCoord2(u, v);
            GL.Vertex3((float)p.X, (float)p.Y, (float)-p.Z);
        }

        public void Dispose()
        {
            if (material) UnityEngine.Object.Destroy(material);
        }
    }
}
