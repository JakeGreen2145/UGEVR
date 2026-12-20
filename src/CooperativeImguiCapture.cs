using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    /// <summary>Runs an explicitly owned immediate-mode draw into a private target.</summary>
    public sealed class CooperativeImguiCapture
    {
        readonly RenderTexture target;
        readonly Action<RenderTexture> draw;
        readonly int ownerThread=Thread.CurrentThread.ManagedThreadId;
        [ThreadStatic] static bool capturing;

        public CooperativeImguiCapture(RenderTexture target,Action<RenderTexture> draw)
        {
            if (target==null) throw new ArgumentNullException(nameof(target));
            if (draw==null) throw new ArgumentNullException(nameof(draw));
            this.target=target;
            this.draw=draw;
        }

        /// <summary>Returns false for the ordinary pass. Use the private result only on success.</summary>
        public bool Render(bool privatePass,RenderTexture ordinaryTarget)
        {
            if (!privatePass) return false;
            if (Thread.CurrentThread.ManagedThreadId!=ownerThread || capturing)
                throw new InvalidOperationException("Private HUD draw needs its owning thread and a non-reentrant call.");

            var previous=RenderTexture.active;
            if (target==null || target==ordinaryTarget || target==previous ||
                !target.IsCreated() || target.width<=0 || target.height<=0 || Camera.current!=null)
                throw new InvalidOperationException("Private HUD draw requires a live unshared target between camera renders.");
            bool write=GL.sRGBWrite,invert=GL.invertCulling;
            capturing=true;
            try
            {
                GL.PushMatrix();
                try
                {
                    RenderTexture.active=target;
                    if (RenderTexture.active!=target)
                        throw new InvalidOperationException("Private HUD target did not bind.");
                    GL.sRGBWrite=target.sRGB;
                    GL.invertCulling=false;
                    GL.Clear(true,true,Color.clear);
                    draw(target);
                    if (target==null || !target.IsCreated() || RenderTexture.active!=target || Camera.current!=null)
                        throw new InvalidOperationException("Host changed the private HUD render context. Discard the sample.");
                }
                finally { GL.PopMatrix(); }
                return true;
            }
            finally
            {
                try { RenderTexture.active=previous; }
                finally
                {
                    try { GL.sRGBWrite=write; }
                    finally
                    {
                        try { GL.invertCulling=invert; }
                        finally { capturing=false; }
                    }
                }
            }
        }
    }
}
