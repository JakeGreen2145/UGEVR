using System;
using UnityEngine;
using Ugevr;

internal static class WorldCanvasIsolationChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var root=new RectTransform {
            localPosition=new Vector3(.25f,.5f,2),
            localRotation=new Quaternion(0,0,0,1),
            localScale=new Vector3(.01f,.01f,.01f)
        };
        var graphic=new CanvasRenderer();
        root.gameObject.layer=3;
        graphic.gameObject.layer=4;
        graphic.gameObject.transform.SetParent(root,false);
        var world=new Canvas {gameObject=root.gameObject,renderMode=RenderMode.WorldSpace,
            Rects=new[]{root},Renderers=new[]{graphic}};
        var unrelated=new Canvas {renderMode=RenderMode.WorldSpace};
        unrelated.gameObject.layer=3;
        var sceneMarker=new GameObject {layer=4};
        var intruder=new GameObject {layer=27,activeInHierarchy=false};
        var target=new RenderTexture {width=256,height=192};
        var authoredView=new Camera {targetTexture=target,cullingMask=1<<3|1<<4};
        var camera=new Camera();
        var position=root.localPosition;
        var rotation=root.localRotation;
        var scale=root.localScale;
        int renders=0;
        void CheckExclusiveRender()
        {
            ++renders;
            check(camera.targetTexture==target && camera.cullingMask==1<<27 &&
                root.gameObject.layer==27 && graphic.gameObject.layer==27 &&
                (camera.cullingMask & (1<<unrelated.gameObject.layer | 1<<sceneMarker.layer))==0,
                "dedicated camera sees the owned world Canvas and excludes ordinary markers");
            check(world.renderMode==RenderMode.WorldSpace && world.worldCamera==null &&
                root.localPosition.Equals(position) && root.localRotation.Equals(rotation) && root.localScale.Equals(scale),
                "world Canvas pose and binding stay authored during isolated rendering");
        }

        OverlayLayerLease Capture(Action render,Action<InvalidOperationException> refused)
        {
            var lease=new OverlayLayerLease(new[]{root.gameObject,graphic.gameObject},27);
            using(lease)
            {
                try
                {
                    lease.Apply();
                    lease.ValidateExclusive("before world Canvas render");
                    OverlayCameraPass.Prepare(authoredView,camera,lease.Mask);
                    camera.RenderAction=render;
                    OverlayCameraPass.Render(camera);
                    lease.ValidateExclusive("after world Canvas render");
                }
                catch(InvalidOperationException error) when(refused!=null) { refused(error); }
            }
            check(camera.targetTexture==null && root.gameObject.layer==3 && graphic.gameObject.layer==4 &&
                unrelated.gameObject.layer==3 && sceneMarker.layer==4 && authoredView.targetTexture==target &&
                authoredView.cullingMask==(1<<3|1<<4),
                "cleanup releases the borrowed target and restores exactly the owned layers");
            return lease;
        }

        Canvas.Instances.Add(world);
        Canvas.Instances.Add(unrelated);
        Resources.Extras.Add(sceneMarker);
        try
        {
            var successful=Capture(CheckExclusiveRender,null);
            check(renders==1 && successful.Errors.Length==0,"one isolated world Canvas render completes");

            bool intrusionRefused=false;
            var collision=Capture(() =>
            {
                CheckExclusiveRender();
                Resources.Extras.Add(intruder);
            },error => intrusionRefused=error.Message.Contains("unowned scene object"));
            check(intrusionRefused && renders==2 && collision.Errors.Length>0 &&
                intruder.layer==27 && !intruder.activeInHierarchy,
                "late foreign layer occupant invalidates the result and is preserved");
            Resources.Extras.Remove(intruder);

            bool renderFailed=false;
            var fault=Capture(() =>
            {
                CheckExclusiveRender();
                throw new InvalidOperationException("fixture world render failed");
            },error => renderFailed=error.Message=="fixture world render failed");
            check(renderFailed && renders==3 && fault.Errors.Length==0,
                "renderer failure unwinds the layer and target scopes");
            check(world.renderMode==RenderMode.WorldSpace && world.worldCamera==null &&
                root.localPosition.Equals(position) && root.localRotation.Equals(rotation) && root.localScale.Equals(scale),
                "all paths preserve the authored world Canvas pose and binding");
        }
        finally
        {
            Canvas.Instances.Remove(world);
            Canvas.Instances.Remove(unrelated);
            Resources.Extras.Remove(sceneMarker);
            Resources.Extras.Remove(intruder);
        }
    }
}
