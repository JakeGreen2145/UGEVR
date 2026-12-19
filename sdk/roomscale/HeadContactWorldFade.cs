using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr.Roomscale
{
    // Invoke on the world-only image, before dedicated injector controls are drawn.
    // The host owns both targets and remains responsible for composing controls.
    public sealed class HeadContactWorldFade : IDisposable
    {
        readonly HeadContact contact;
        Material material;

        public HeadContactWorldFade(HeadContact contact, Shader shader)
        {
            this.contact = contact ?? throw new ArgumentNullException(nameof(contact));
            if (!shader || shader.name != "Hidden/UGEVR/HeadContactWorldFade" || !shader.isSupported)
                throw new ArgumentException("The supported UGEVR world fade shader is required.", nameof(shader));
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        public void CompositeWorld(RenderTexture source, RenderTexture destination, ulong frame, Scene scene)
        {
            if (!source || !destination || source == destination)
                throw new ArgumentException("World fade requires separate, explicitly owned render targets.");
            float opacity = material ? contact.Read(frame, scene).Opacity : 0;
            var previousTarget = RenderTexture.active;
            bool previousSrgb = GL.sRGBWrite;
            try
            {
                if (opacity == 0) Graphics.Blit(source, destination);
                else
                {
                    material.SetFloat("_Opacity", opacity);
                    Graphics.Blit(source, destination, material, 0);
                }
            }
            finally
            {
                RenderTexture.active = previousTarget;
                GL.sRGBWrite = previousSrgb;
            }
        }

        public void Dispose()
        {
            if (!material) return;
            UnityEngine.Object.Destroy(material);
            material = null;
        }
    }
}
