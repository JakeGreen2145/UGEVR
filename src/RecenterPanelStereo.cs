using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class RecenterPanelStereo : IDisposable
    {
        readonly RecenterPanelTexture surface = new RecenterPanelTexture();
        Material material;

        public static bool Supported
        {
            get
            {
                var shader = Shader.Find("Unlit/Texture");
                return shader && shader.isSupported;
            }
        }

        public void Draw(RecenterPanel panel, RigidPose head, StereoOptics optics, RenderTexture[] eyes,
            ControlledPanelPlacement preview = ControlledPanelPlacement.Fixed)
        {
            if (!material)
            {
                var shader = Shader.Find("Unlit/Texture");
                if (!shader || !shader.isSupported) throw new InvalidOperationException("Panel requires Unlit/Texture.");
                material = new Material(shader);
            }
            material.mainTexture = surface.Render(panel.Hover, panel.Pressed, panel.EditingPlacement, preview, panel.NavigatingPlacement, panel);
            var previous = RenderTexture.active;
            bool write = GL.sRGBWrite, invert = GL.invertCulling;
            // Keep scene depth intact and prevent game geometry occluding the controls.
            var depth = RenderTexture.GetTemporary(eyes[0].width, eyes[0].height, 24, RenderTextureFormat.Depth);
            try
            {
                if (!depth || (!depth.IsCreated() && !depth.Create()))
                    throw new InvalidOperationException("Panel depth unavailable.");
                GL.PushMatrix();
                try
                {
                    GL.invertCulling = false;
                    for (int i = 0; i < 2; i++)
                    {
                        var target = eyes[i];
                        Graphics.SetRenderTarget(target.colorBuffer, depth.depthBuffer);
                        GL.sRGBWrite = target.sRGB;
                        GL.Clear(true, false, Color.black);
                        DrawEye(panel.Anchor, panel.ScaledPixelsPerMeter, head, optics[i]);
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
                        finally { if (depth) RenderTexture.ReleaseTemporary(depth); }
                    }
                }
            }
        }

        void DrawEye(RigidPose anchor, double pixelsPerMeter, RigidPose head, StereoOptics.Eye eye)
        {
            var offset = eye.EyeToHead;
            var inverse = (head.Rotation * offset.Rotation).Inverse();
            var center = inverse.Rotate(anchor.Position - head.Position - head.Rotation.Rotate(offset.Position));
            var rotation = inverse * anchor.Rotation;
            var x = rotation.Rotate(new Position(.5 * RecenterPanel.Width / pixelsPerMeter, 0, 0));
            var y = rotation.Rotate(new Position(0, .5 * RecenterPanel.Height / pixelsPerMeter, 0));
            GL.modelview = Matrix4x4.identity;
            GL.LoadProjectionMatrix(EyeCameraProjection.Projection(eye, .01f, 100f));
            if (!material.SetPass(0)) throw new InvalidOperationException("Panel material pass unavailable.");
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
            try { if (material) UnityEngine.Object.Destroy(material); }
            finally { material = null; surface.Dispose(); }
        }
    }
}
