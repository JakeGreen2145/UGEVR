using UnityEngine;

namespace Ugevr
{
    // One completed stereo pair buys at most one automatic desktop pass.
    // Delay writes until LateUpdate so ordinary game updates see their own
    // state. Redirecting targetTexture could overwrite a submitted eye and
    // would redirect SpectatorOutput's null-destination backbuffer blit.
    internal sealed class DesktopRenderSuppression
    {
        Camera pending, owned;
        int mask;
        CameraClearFlags clear;
        long selection;
        ulong generation;
        bool yielded;

        public bool Pending { get { return !ReferenceEquals(pending,null); } }

        // WaitForEndOfFrame can be skipped. Never carry an outstanding
        // write into another frame, but leave an unused pair armed.
        public void BeforeUpdate()
        {
            if(!ReferenceEquals(owned,null)) Restore();
        }

        public void AfterPair(Camera camera,long token,ulong session)
        {
            if(token!=selection || generation!=session) yielded=false;
            selection=token;
            generation=session;
            if(!yielded) pending=camera;
        }

        public void BeforeDesktop(Camera selected,bool flat)
        {
            var camera=pending;
            pending=null;
            if(flat || !ReferenceEquals(camera,selected) ||
                (!CameraLifetime.DesktopCandidate(camera) && !CameraLifetime.OffscreenSceneMain(camera))) return;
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
            pending=null;
            var camera=owned;
            owned=null;
            if(ReferenceEquals(camera,null) || camera==null) return;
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
