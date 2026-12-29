using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class RecenterPanelStereo : IDisposable
    {
        readonly RecenterPanelTexture surface = new RecenterPanelTexture();
        AgentChatPanelTexture chatSurface;
        Material material;

        public static bool Supported { get { return StereoQuad.Supported; } }

        public void Draw(RecenterPanel panel, RigidPose head, StereoOptics optics, RenderTexture[] eyes,
            ControlledPanelPlacement preview = ControlledPanelPlacement.Fixed, AgentChatOverlay chat = null)
        {
            if (!material) material = StereoQuad.CreateMaterial();
            double width = RecenterPanel.Width / panel.ScaledPixelsPerMeter;
            double height = RecenterPanel.Height / panel.ScaledPixelsPerMeter;
            if (chat == null)
                material.mainTexture = surface.Render(panel.Hover, panel.Pressed, panel.EditingPlacement, preview, panel.NavigatingPlacement, panel);
            else
            {
                if (chatSurface == null) chatSurface = new AgentChatPanelTexture();
                material.mainTexture = chatSurface.Render(chat);
                width = AgentChatOverlay.Width / AgentChatOverlay.PixelsPerMeter;
                height = AgentChatOverlay.Height / AgentChatOverlay.PixelsPerMeter;
            }
            // Borrow a separate depth buffer so scene depth survives the overlay.
            var depth = RenderTexture.GetTemporary(eyes[0].width, eyes[0].height, 24, RenderTextureFormat.Depth);
            try
            {
                if (!depth || (!depth.IsCreated() && !depth.Create()))
                    throw new InvalidOperationException("Panel depth unavailable.");
                StereoQuad.Draw(material, eyes, optics, head, panel.Anchor, .5 * width, .5 * height, depth);
            }
            finally { if (depth) RenderTexture.ReleaseTemporary(depth); }
        }

        public void Dispose()
        {
            try { if (material) UnityEngine.Object.Destroy(material); }
            finally { material = null; surface.Dispose(); chatSurface?.Dispose(); }
        }
    }

    // Both full-screen sources and in-scene panels are textured quads in
    // tracking space. Only overlays supply a separate depth attachment.
    internal static class StereoQuad
    {
        // SRP players frequently strip the legacy Unlit shader. Unity's built-in
        // copy pass samples _MainTex with the supplied UVs and does not blend
        // the source alpha, which may be zero after SRP post-processing.
        static Shader FindTextureShader()
        {
            var shader = Shader.Find("Unlit/Texture");
            if (shader && shader.isSupported) return shader;
            shader = Shader.Find("Hidden/BlitCopy");
            if (shader && shader.isSupported) return shader;
            shader = Shader.Find("Hidden/Internal-GUITexture");
            return shader && shader.isSupported ? shader : null;
        }

        public static bool Supported { get { return FindTextureShader() != null; } }

        internal static Material CreateMaterial()
        {
            var shader = FindTextureShader();
            if (!shader) throw new InvalidOperationException("Stereo display requires a supported texture shader.");
            return new Material(shader);
        }

        internal static void Draw(Material material, RenderTexture[] eyes, StereoOptics optics,
            RigidPose head, RigidPose anchor, double halfWidth, double halfHeight, RenderTexture overlayDepth,
            RenderTexture rightSource = null, bool flipY = false)
        {
            using (new RenderTargetScope(pushMatrix: true))
            {
                GL.invertCulling = flipY;
                for (int i = 0; i < 2; ++i)
                {
                    var target = eyes[i];
                    if (overlayDepth) Graphics.SetRenderTarget(target.colorBuffer, overlayDepth.depthBuffer);
                    else RenderTexture.active = target;
                    GL.sRGBWrite = target.sRGB;
                    GL.Clear(true, !overlayDepth, Color.black);
                    if (i == 1 && rightSource) material.mainTexture = rightSource;
                    DrawEye(material, optics[i], head, anchor, halfWidth, halfHeight, flipY);
                }
            }
        }

        static void DrawEye(Material material, StereoOptics.Eye eye, RigidPose head,
            RigidPose anchor, double halfWidth, double halfHeight, bool flipY)
        {
            var offset = eye.EyeToHead;
            var inverse = (head.Rotation * offset.Rotation).Inverse();
            var center = inverse.Rotate(anchor.Position - head.Position - head.Rotation.Rotate(offset.Position));
            var rotation = inverse * anchor.Rotation;
            var x = rotation.Rotate(new Position(halfWidth, 0, 0));
            var y = rotation.Rotate(new Position(0, halfHeight, 0));
            float far = (float)Math.Max(100, center.Z + Math.Abs(x.Z) + Math.Abs(y.Z) + 1);
            GL.modelview = Matrix4x4.identity;
            var projection = EyeCameraProjection.Projection(eye, .01f, far);
            if (flipY)
            {
                projection[1, 1] *= -1;
                projection[1, 2] *= -1;
            }
            GL.LoadProjectionMatrix(projection);
            if (!material.SetPass(0)) throw new InvalidOperationException("Stereo quad material pass unavailable.");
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
    }
}
