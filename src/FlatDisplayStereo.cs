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
            material.mainTexture = source;
            try
            {
                StereoQuad.Draw(material, eyes, optics,
                    new RigidPose(default(Position), Orientation.Identity),
                    new RigidPose(new Position(0, 0, 2), Orientation.Identity),
                    halfWidth, halfWidth * source.height / source.width, null);
            }
            finally { material.mainTexture = null; }
        }

        public void Dispose()
        {
            if (material) UnityEngine.Object.Destroy(material);
        }
    }
}
