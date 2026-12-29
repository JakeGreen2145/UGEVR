using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class FlatDisplayStereo : IDisposable
    {
        readonly Material material;

        internal static bool Supported { get { return StereoQuad.Supported; } }

        internal FlatDisplayStereo()
        {
            material = StereoQuad.CreateMaterial();
            material.name = "UGEVR Flat Display";
        }

        internal void Draw(RenderTexture source, RenderTexture[] eyes, StereoOptics optics)
        {
            // A head-locked screen two meters away preserves desktop aspect.
            const double halfWidth = .9;
            Draw(source, null, eyes, optics, new RigidPose(default(Position), Orientation.Identity),
                new RigidPose(new Position(0, 0, 2), Orientation.Identity), halfWidth, halfWidth * source.height / source.width);
        }

        internal void Draw(RenderTexture left, RenderTexture right, RenderTexture[] eyes, StereoOptics optics,
            RigidPose head, RigidPose anchor, double halfWidth, double halfHeight, bool flipY = false)
        {
            material.mainTexture = left;
            try { StereoQuad.Draw(material, eyes, optics, head, anchor, halfWidth, halfHeight, null, right, flipY); }
            finally { if (material) material.mainTexture = null; }
        }

        public void Dispose()
        {
            if (material) UnityEngine.Object.Destroy(material);
        }
    }
}
