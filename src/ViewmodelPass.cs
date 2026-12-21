using System;
using UnityEngine;

namespace Ugevr
{
    // Built-in only. The child follows the tracked scene transform. Its
    // separate clip range is encoded in the supplied per-eye projection.
    internal static class ViewmodelPass
    {
        // Newer engines expose the effective asset including quality
        // overrides. The older Built-in player only has renderPipelineAsset.
        static readonly System.Reflection.PropertyInfo pipeline=
            typeof(UnityEngine.Rendering.GraphicsSettings).GetProperty("currentRenderPipeline") ??
            typeof(UnityEngine.Rendering.GraphicsSettings).GetProperty("renderPipelineAsset");

        public static bool BuiltIn
        {
            get { return pipeline!=null && pipeline.GetValue(null,null)==null; }
        }

        public static bool Compatible(Camera scene,Camera child)
        {
            if(scene==null || child==null || child.transform.parent!=scene.transform ||
               child.targetDisplay!=scene.targetDisplay || !(child.depth>scene.depth) ||
               child.clearFlags!=CameraClearFlags.Depth || child.cullingMask==0 ||
               (child.cullingMask & scene.cullingMask)!=0) return false;
            var p=child.transform.localPosition;
            var q=child.transform.localRotation;
            return p.x==0 && p.y==0 && p.z==0 && q.x==0 && q.y==0 && q.z==0 && Math.Abs(q.w)==1;
        }

        static bool Same(Matrix4x4 a,Matrix4x4 b)
        {
            for(int i=0;i<16;i++) if(a[i]!=b[i]) return false;
            return true;
        }

        public static void Render(Camera scene,Camera child,RenderTexture target,Matrix4x4 view,
                                  Matrix4x4 projection,int uiMask)
        {
            if(!BuiltIn || !Compatible(scene,child) || !CameraLifetime.DesktopCandidate(child) ||
               target==null || scene.targetTexture!=target || (child.cullingMask & uiMask)!=0)
                throw new InvalidOperationException("Viewmodel camera changed or shares a UI layer.");
            var mask=child.cullingMask;
            var desktop=child.rect;
            var full=new Rect(0,0,1,1);
            using(var restore=CameraState.ForViewmodel(child))
            {
                child.targetTexture=target;
                child.rect=full;
                child.worldToCameraMatrix=view;
                child.projectionMatrix=projection;
                restore.PrepareEyeCulling();
                bool changed=false;
                Camera.CameraCallback observe=delegate(Camera c)
                {
                    if(c!=child) return;
                    try
                    {
                        changed|=c.targetTexture!=target || c.clearFlags!=CameraClearFlags.Depth ||
                                 c.cullingMask!=mask || !UnityValue.Same(c.rect, full) ||
                                 !Same(view,c.worldToCameraMatrix) || !Same(projection,c.projectionMatrix);
                    }
                    catch(Exception) { changed=true; }
                };
                Camera.onPreRender+=observe;
                try { child.Render(); }
                finally { Camera.onPreRender-=observe; }
                restore.VerifyEyeCulling();
                if(changed || !Compatible(scene,child))
                    throw new InvalidOperationException("Viewmodel camera changed during eye rendering.");
            }
            if(!CameraLifetime.DesktopCandidate(child) || !UnityValue.Same(child.rect, desktop))
                throw new InvalidOperationException("Viewmodel camera did not return to the desktop.");
        }
    }
}
