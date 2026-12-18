using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using Valve.VR;

namespace Ugevr
{
    // Explicit image-capture diagnostics only. Query engine properties, never game getters.
    public static class CameraDiagnostics
    {
        const int Limit=64;
        static string Number(float value) { return Single.IsNaN(value) || Single.IsInfinity(value)?"null":value.ToString("R",CultureInfo.InvariantCulture); }
        internal static string Text(string value)
        {
            if (value==null) return "null";
            if (value.Length>256) value=value.Substring(0,256);
            var text=new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c=='"' || c=='\\') text.Append('\\').Append(c);
                else if (c<32) text.Append("\\u").Append(((int)c).ToString("x4"));
                else text.Append(c);
            }
            return text.Append('"').ToString();
        }
        // Only the local TRS chain is needed to investigate translation cancellation.
        // Do not collect game object names or enumerate siblings.
        public static string EyeHierarchy(Transform eye,bool atTranslationLimit,Vector3? beforeAxis,Vector3? beforeFinish)
        {
            var text=new StringBuilder("{\"localTrs\":[");
            int count=0;
            while(eye!=null && count<32)
            {
                if(count++!=0) text.Append(',');
                var p=eye.localPosition;
                var q=eye.localRotation;
                var s=eye.localScale;
                text.Append('[').Append(Number(p.x)).Append(',').Append(Number(p.y)).Append(',').Append(Number(p.z))
                    .Append(',').Append(Number(q.x)).Append(',').Append(Number(q.y)).Append(',').Append(Number(q.z)).Append(',').Append(Number(q.w))
                    .Append(',').Append(Number(s.x)).Append(',').Append(Number(s.y)).Append(',').Append(Number(s.z)).Append(']');
                eye=eye.parent;
            }
            text.Append(']');
            if(beforeAxis.HasValue)
            {
                var v=beforeAxis.Value;
                text.Append(",\"beforeAxis\":[").Append(Number(v.x)).Append(',').Append(Number(v.y))
                    .Append(',').Append(Number(v.z)).Append(']');
            }
            if(beforeFinish.HasValue)
            {
                var v=beforeFinish.Value;
                text.Append(",\"beforeFinish\":[").Append(Number(v.x)).Append(',').Append(Number(v.y))
                    .Append(',').Append(Number(v.z)).Append(']');
            }
            return text.Append(",\"complete\":").Append(eye==null?"true":"false")
                .Append(",\"atTranslationLimit\":").Append(atTranslationLimit?"true":"false").Append('}').ToString();
        }

        public static string Matrix(Matrix4x4 matrix)
        {
            var text=new StringBuilder("[");
            for (int row=0;row<4;++row)
            {
                if (row!=0) text.Append(','); text.Append('[');
                for (int col=0;col<4;++col) { if (col!=0) text.Append(','); text.Append(Number(matrix[row,col])); }
                text.Append(']');
            }
            return text.Append(']').ToString();
        }
        static string RectValue(Rect value) { return "["+Number(value.x)+","+Number(value.y)+","+Number(value.width)+","+Number(value.height)+"]"; }
        static string Target(RenderTexture target)
        {
            return target==null?"null":"{\"name\":"+Text(target.name)+",\"width\":"+target.width+",\"height\":"+target.height+"}";
        }
        static object Property(object instance,string name)
        {
            try { var property=instance.GetType().GetProperty(name,BindingFlags.Public|BindingFlags.Instance); return property==null?null:property.GetValue(instance,null); }
            catch { return null; }
        }
        static string PropertyText(object instance,string name)
        {
            object value=Property(instance,name); return value==null?"null":Text(Convert.ToString(value,CultureInfo.InvariantCulture));
        }
        static void NearbyRenderers(StringBuilder body,Camera camera,float radius)
        {
            var renderers=UnityEngine.Object.FindObjectsOfType(typeof(Renderer));
            int count=0;
            var point=camera.transform.position;
            body.Append(",\"nearbyRenderers\":[");
            foreach(Renderer renderer in renderers)
            {
                if(renderer==null || !renderer.enabled || (camera.cullingMask & (1<<renderer.gameObject.layer))==0) continue;
                var bounds=renderer.bounds;
                if(bounds.SqrDistance(point)>radius*radius) continue;
                if(++count>Limit) continue;
                if(count>1) body.Append(',');
                var parent=renderer.transform.parent;
                body.Append("{\"name\":").Append(Text(renderer.name)).Append(",\"parent\":").Append(Text(parent==null?null:parent.name))
                    .Append(",\"type\":").Append(Text(renderer.GetType().Name)).Append(",\"layer\":").Append(renderer.gameObject.layer)
                    .Append(",\"layerName\":").Append(Text(LayerMask.LayerToName(renderer.gameObject.layer)))
                    .Append(",\"distanceSquared\":").Append(Number(bounds.SqrDistance(point))).Append('}');
            }
            body.Append("],\"nearbyRendererCount\":").Append(count);
        }
        public static void Write(string directory,int frame,CVRSystem runtime,Camera selected,Matrix4x4[] beforeRender,string overlayState,float nearbyRadius=0)
        {
            Camera[] cameras=Camera.allCameras;
            var body=new StringBuilder("{\"diagnosticVersion\":1,\"gameFrame\":").Append(Time.frameCount)
                .Append(",\"applicationFocused\":").Append(Application.isFocused?"true":"false")
                .Append(",\"runInBackground\":").Append(Application.runInBackground?"true":"false")
                .Append(",\"screenWidth\":").Append(Screen.width).Append(",\"screenHeight\":").Append(Screen.height)
                .Append(",\"selectedCamera\":").Append(selected==null?"null":Text(selected.name))
                .Append(",\"cameraCount\":").Append(cameras.Length).Append(",\"cameraLimit\":").Append(Limit)
                .Append(",\"cameras\":[");
            for (int i=0;i<cameras.Length && i<Limit;++i)
            {
                Camera camera=cameras[i]; if (i!=0) body.Append(',');
                body.Append("{\"name\":").Append(Text(camera.name)).Append(",\"instanceId\":").Append(camera.GetInstanceID())
                    .Append(",\"enabled\":").Append(camera.enabled?"true":"false").Append(",\"orthographic\":").Append(camera.orthographic?"true":"false")
                    .Append(",\"depth\":").Append(Number(camera.depth)).Append(",\"cullingMask\":").Append(camera.cullingMask)
                    .Append(",\"renderingPath\":").Append(Text(camera.renderingPath.ToString())).Append(",\"actualRenderingPath\":").Append(Text(camera.actualRenderingPath.ToString()))
                    .Append(",\"fieldOfView\":").Append(Number(camera.fieldOfView))
                    .Append(",\"clearFlags\":").Append(Text(camera.clearFlags.ToString())).Append(",\"target\":").Append(Target(camera.targetTexture))
                    .Append(",\"targetDisplay\":").Append(camera.targetDisplay)
                    .Append(",\"rect\":").Append(RectValue(camera.rect)).Append(",\"pixelRect\":").Append(RectValue(camera.pixelRect))
                    .Append(",\"near\":").Append(Number(camera.nearClipPlane)).Append(",\"far\":").Append(Number(camera.farClipPlane))
                    .Append(",\"stereoEnabled\":").Append(PropertyText(camera,"stereoEnabled")).Append(",\"stereoTargetEye\":").Append(PropertyText(camera,"stereoTargetEye"))
                    .Append(",\"stereoActiveEye\":").Append(PropertyText(camera,"stereoActiveEye")).Append(",\"projectionAfterRestore\":").Append(Matrix(camera.projectionMatrix))
                    .Append(",\"components\":[");
                Component[] components=camera.GetComponents<Component>();
                for (int j=0;j<components.Length && j<Limit;++j) { if (j!=0) body.Append(','); body.Append(components[j]==null?"null":Text(components[j].GetType().FullName)); }
                body.Append("],\"componentCount\":").Append(components.Length).Append('}');
            }
            body.Append("],\"projectionRaw\":[");
            for (int eye=0;eye<2;++eye)
            {
                if (eye!=0) body.Append(','); float left=0,right=0,top=0,bottom=0;
                runtime.GetProjectionRaw((EVREye)eye,ref left,ref right,ref top,ref bottom);
                body.Append("{\"eye\":").Append(eye).Append(",\"left\":").Append(Number(left)).Append(",\"right\":").Append(Number(right))
                    .Append(",\"top\":").Append(Number(top)).Append(",\"bottom\":").Append(Number(bottom))
                    .Append(",\"beforeRenderCallback\":").Append(Matrix(beforeRender[eye])).Append('}');
            }
            body.Append("],\"canvasLimit\":").Append(Limit).Append(",\"canvases\":[");
            int canvasCount=0,rootCount=0;
            Type canvasType=Type.GetType("UnityEngine.Canvas, UnityEngine.UIModule",false) ?? Type.GetType("UnityEngine.Canvas, UnityEngine",false);
            if (canvasType!=null)
            {
                UnityEngine.Object[] canvases=UnityEngine.Object.FindObjectsOfType(canvasType); canvasCount=canvases.Length;
                foreach (UnityEngine.Object canvas in canvases)
                {
                    object root=Property(canvas,"isRootCanvas"); if (root is bool && !(bool)root) continue;
                    ++rootCount; if (rootCount>Limit) continue; if (rootCount>1) body.Append(',');
                    Camera worldCamera=Property(canvas,"worldCamera") as Camera;
                    body.Append("{\"name\":").Append(Text(canvas.name)).Append(",\"instanceId\":").Append(canvas.GetInstanceID())
                        .Append(",\"renderMode\":").Append(PropertyText(canvas,"renderMode")).Append(",\"worldCamera\":").Append(worldCamera==null?"null":Text(worldCamera.name))
                        .Append(",\"sortingOrder\":").Append(PropertyText(canvas,"sortingOrder")).Append(",\"targetDisplay\":").Append(PropertyText(canvas,"targetDisplay"))
                        .Append(",\"planeDistance\":").Append(PropertyText(canvas,"planeDistance")).Append('}');
                }
            }
            body.Append(']');
            if(nearbyRadius>0) NearbyRenderers(body,selected,nearbyRadius);
            body.Append(",\"canvasTypeAvailable\":").Append(canvasType==null?"false":"true").Append(",\"canvasCount\":").Append(canvasCount)
                .Append(",\"rootCanvasCount\":").Append(rootCount).Append(",\"overlayCapture\":").Append(overlayState ?? "null")
                .Append(",\"scope\":\"Enabled cameras and active root canvases after eye restoration. Projection matrices were sampled before game render callbacks. Snapshot queries do not execute game getters or mutate game state.\"}");
            File.WriteAllText(Path.Combine(directory,"capture-diagnostics-"+frame+".json"),body.ToString());
        }
    }
}
