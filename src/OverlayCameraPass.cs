using System;
using UnityEngine;

namespace Ugevr
{
    public static class OverlayCameraPass
    {
        public static void Prepare(Camera scene,Camera ui,int isolatedMask,bool lightweight=false)
        {
            if(scene==null || ui==null || scene==ui || scene.targetTexture==null) throw new InvalidOperationException("UI pass requires separate scene/UI cameras and a live eye target.");
            ui.CopyFrom(scene);
            ui.enabled=false;
            ui.transform.position=scene.transform.position;ui.transform.rotation=scene.transform.rotation;
            ui.worldToCameraMatrix=scene.worldToCameraMatrix;ui.projectionMatrix=scene.projectionMatrix;
            ui.targetTexture=scene.targetTexture;ui.rect=scene.rect;
            // CopyFrom can import a desktop-only override into our UI camera.
#if UGEVR_UNITY53
            Unity53.RequireMono(ui);
#else
            ui.ResetCullingMatrix();
#endif
            ui.cullingMask=isolatedMask;
            ui.clearFlags=CameraClearFlags.Depth;
            ui.backgroundColor=Color.clear;
            ui.renderingPath=RenderingPath.Forward;
            ui.useOcclusionCulling=false;
            if(lightweight)
            {
                // CopyFrom also brings scene post-processing requirements to
                // this effect-free camera. Keep the target's depth attachment
                // for UI depth testing, but skip generating shader textures.
                ui.depthTextureMode=DepthTextureMode.None;
                ui.allowHDR=false;
#if UGEVR_UNITY55
                Unity55.RequireSingleSample(ui.targetTexture);
#else
                ui.allowMSAA=false;
#endif
            }
        }
        public static void Render(Camera ui)
        {
            try {ui.Render();}
            finally {if(ui!=null) ui.targetTexture=null;}
        }
    }
}
