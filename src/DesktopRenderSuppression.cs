using System;
using UnityEngine;

namespace Ugevr
{
    internal interface ISrpDesktopPass
    {
        bool CanSuppressDesktop(Camera source,Camera overlay,object pipeline);
    }

    internal interface IDesktopOverride
    {
        void BeforeDesktop(Camera camera);
        void Restore();
    }

    // One completed stereo pair buys at most one automatic desktop pass.
    // Delay writes until LateUpdate so ordinary game updates see their own
    // state. Redirecting targetTexture could overwrite a submitted eye and
    // would redirect SpectatorOutput's null-destination backbuffer blit.
    internal sealed class DesktopRenderSuppression
    {
        Camera pending, owned, pendingOverlay;
        object pendingPipeline;
        ISrpDesktopPass pendingPass;
        int mask;
        CameraClearFlags clear;
        long selection;
        ulong generation;
        bool yielded, paused;
        public IDesktopOverride Override { get; set; }

        internal static DesktopRenderSuppression Bind(Func<string,string,bool,string,bool> read, bool? profile=null)
        {
            bool configured=read("Rendering","SuppressRedundantDesktopRender",true,
                "Skip redundant desktop scene draws after stereo pairs. The desktop may freeze without an OpenVR spectator eye. Set false to keep normal draws. Restart required.");
            return (profile ?? configured) ? new DesktopRenderSuppression() : null;
        }

        public void SetPaused(bool value)
        {
            paused=value;
            if(value) Restore();
        }

        public bool Pending { get { return !ReferenceEquals(pending,null); } }

        // WaitForEndOfFrame can be skipped. Never carry an outstanding
        // write into another frame, but leave an unused pair armed.
        public void BeforeUpdate()
        {
            Override?.Restore();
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
            if(flat || paused || Time.timeScale==0 || !ReferenceEquals(camera,selected) ||
                !CameraLifetime.DesktopCandidate(camera)) return;
            if(pass==null)
            {
                if(Override!=null) { Override.BeforeDesktop(camera); return; }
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
            mask=camera.cullingMask;
            if(mask==0) return;
            clear=camera.clearFlags;
            owned=camera;
            try
            {
                camera.cullingMask=0;
                camera.clearFlags=CameraClearFlags.Nothing;
            }
            catch { Restore(); throw; }
        }

        // Release fields independently. A foreign write to either yields
        // both for the rest of this camera selection and VR generation.
        // Clear ownership up front so a persistent setter fault cannot trap
        // shutdown or failure cleanup in a retry loop.
        public void Restore()
        {
            Cancel();
            Override?.Restore();
            var camera=owned;
            owned=null;
            if(ReferenceEquals(camera,null) || camera==null) return;
            try { RestoreFields(camera); }
            catch
            {
                // One bounded retry for a transient Unity setter failure. Never
                // keep ownership across failure cleanup or borrow again on this selection.
                yielded=true;
                if(camera!=null) RestoreFields(camera);
                throw;
            }
        }

        void RestoreFields(Camera camera)
        {
            try
            {
                if(camera.cullingMask==0) camera.cullingMask=mask;
                else yielded=true;
            }
            finally
            {
                if(camera.clearFlags==CameraClearFlags.Nothing) camera.clearFlags=clear;
                else yielded=true;
            }
        }
    }
}
