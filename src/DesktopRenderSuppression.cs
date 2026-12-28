using System;
using UnityEngine;

namespace Ugevr
{
    internal interface ISrpDesktopPass
    {
        bool CanSuppressDesktop(Camera source,Camera overlay,object pipeline);
    }

    // One completed stereo pair buys at most one skipped desktop pass.
    // Disable after game LateUpdate so Unity skips camera callbacks and post-processing.
    internal sealed class DesktopRenderSuppression
    {
        Camera pending, owned, pendingOverlay;
        object pendingPipeline;
        ISrpDesktopPass pendingPass;
        long selection;
        ulong generation;
        bool yielded, paused;

        internal static DesktopRenderSuppression Bind(Func<string,string,bool,string,bool> read, bool? profile=null)
        {
            bool configured=read("Rendering","SuppressRedundantDesktopRender",true,
                "Skip the automatic desktop camera pass after stereo pairs. The desktop may freeze without an OpenVR spectator eye. Set false to keep normal draws. Restart required.");
            return (profile ?? configured) ? new DesktopRenderSuppression() : null;
        }

        public void SetPaused(bool value)
        {
            paused=value;
            if(value) Restore();
        }

        public bool Pending { get { return !ReferenceEquals(pending,null); } }

        // Restore before FixedUpdate and Update, leaving an unused pair armed.
        public void BeforeUpdate()
        {
            if(!ReferenceEquals(owned,null)) Restore();
        }

        public void AfterPair(Camera camera,long token,ulong session,
            ISrpDesktopPass pass=null,object pipeline=null,Camera overlay=null)
        {
            if(token!=selection || generation!=session) yielded=false;
            selection=token;
            generation=session;
            // A scene-sized offscreen main can feed a later compositor or HUD.
            // It remains a valid eye source, but its automatic draw is essential.
            Cancel();
            if(paused || yielded || token<=0 || session==0 || camera==null || camera.targetTexture!=null) return;
            pending=camera;
            pendingPass=pass;
            pendingPipeline=pipeline;
            pendingOverlay=overlay;
        }

        void Cancel()
        {
            pending=pendingOverlay=null;
            pendingPass=null;
            pendingPipeline=null;
        }

        public void BeforeDesktop(Camera selected,bool flat)
        {
            var camera=pending;
            var pass=pendingPass;
            var pipeline=pendingPipeline;
            var overlay=pendingOverlay;
            Cancel();
            if(camera==null) return;
            if(!camera.enabled)
            {
                yielded=true;
                return;
            }
            if(flat || paused || Time.timeScale==0 || !ReferenceEquals(camera,selected) ||
                !CameraLifetime.DesktopCandidate(camera)) return;
            if(pass==null)
            {
                if(!ViewmodelPass.BuiltIn || pipeline!=null) return;
            }
            else
            {
                // Only borrow the desktop scene. URP overlays can belong to other
                // stacks, and HDRP owns separate, disabled history cameras.
                if(pipeline==null ||
                    UnityPipelineAccess.GetPipeline==null || !ReferenceEquals(UnityPipelineAccess.GetPipeline(),pipeline) ||
                    (!ReferenceEquals(overlay,null) && !CameraLifetime.DesktopCandidate(overlay)) ||
                    !pass.CanSuppressDesktop(camera,overlay,pipeline)) return;
            }
            owned=camera;
            try { camera.enabled=false; }
            catch { yielded=true; Restore(); throw; }
        }

        // A foreign re-enable yields for the rest of this selection and generation.
        // Clear ownership up front so a persistent setter fault cannot trap
        // shutdown or failure cleanup in a retry loop.
        public void Restore()
        {
            Cancel();
            var camera=owned;
            owned=null;
            if(ReferenceEquals(camera,null) || camera==null) return;
            try
            {
                if(camera.enabled) yielded=true;
                else camera.enabled=true;
            }
            catch
            {
                // One bounded retry for a transient Unity setter failure. Never
                // keep ownership across failure cleanup or borrow again on this selection.
                yielded=true;
                if(camera!=null && !camera.enabled) camera.enabled=true;
                throw;
            }
        }
    }
}
