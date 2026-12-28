using System;
using UnityEngine;

namespace Ugevr
{
    // Restore every borrowed GL setting even if Unity rejects an earlier restore.
    internal readonly struct RenderTargetScope : IDisposable
    {
        readonly RenderTexture target;
        readonly bool write, invert, matrix;

        internal RenderTargetScope(bool pushMatrix)
        {
            target = RenderTexture.active;
            write = GL.sRGBWrite;
            invert = GL.invertCulling;
            matrix = pushMatrix;
            if (matrix) GL.PushMatrix();
        }

        public void Dispose()
        {
            try { if (matrix) GL.PopMatrix(); }
            finally
            {
                try { RenderTexture.active = target; }
                finally
                {
                    try { GL.sRGBWrite = write; }
                    finally { GL.invertCulling = invert; }
                }
            }
        }
    }
}
