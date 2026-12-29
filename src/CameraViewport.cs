using System;
using System.Globalization;
using UnityEngine;

namespace Ugevr
{
    // Only inspect desktop state outside the temporary full-eye camera scope.
    internal sealed class CameraViewport
    {
        readonly int display;
        readonly Rect rect;
        readonly string sceneName,viewmodelName;
        public bool AllowOrthographic { get; set; }
        public bool UniversalStack { get; set; }
        public Camera Viewmodel { get; private set; }
        public bool Stacked { get { return sceneName!=null; } }
        Camera[] candidates=new Camera[8];
        public string Failure { get; private set; }

        CameraViewport(int display,Rect rect,string stack)
        {
            this.display=display;
            this.rect=rect;
            if(!String.IsNullOrEmpty(stack))
            {
                var names=stack.Split(',');
                if(names.Length!=2 || names[0].Trim().Length==0 || names[1].Trim().Length==0 || names[0]==names[1])
                    throw new FormatException("CameraStack expects distinct scene,viewmodel camera names.");
                sceneName=names[0];
                viewmodelName=names[1];
            }
        }

        public static CameraViewport Parse(string value,string stack="")
        {
            if(String.IsNullOrEmpty(value))
            {
                if(!String.IsNullOrEmpty(stack)) throw new FormatException("CameraStack requires CameraViewport.");
                return null;
            }
            var parts=value.Split(',');
            int display;
            if(parts.Length!=5 || !int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out display) ||
               display<0 || display>7)
                throw new FormatException("CameraViewport expects display (0-7),x,y,width,height.");
            var v=new decimal[4];
            for(int i=0;i<4;++i)
                if(!decimal.TryParse(parts[i+1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out v[i]) ||
                   v[i]<0 || v[i]>1)
                    throw new FormatException("CameraViewport coordinates must be normalized decimals.");
            if(v[2]==0 || v[3]==0 || v[0]+v[2]>1 || v[1]+v[3]>1)
                throw new FormatException("CameraViewport must cover a positive area within the display.");
            return new CameraViewport(display,new Rect((float)v[0],(float)v[1],(float)v[2],(float)v[3]),stack);
        }

        public Camera Find()
        {
            Camera child;
            var scene=Resolve(out child);
            Viewmodel=scene==null?null:child;
            return scene;
        }

        Camera Resolve(out Camera child)
        {
            child=null;
            if(Stacked && !UniversalStack && !ViewmodelPass.BuiltIn)
            {
                Failure="CameraStack requires a verified Built-in render pipeline.";
                return null;
            }
            int count=Camera.allCamerasCount;
            if(count>candidates.Length) candidates=new Camera[count];
            Camera selected=null;
            try
            {
                count=Camera.GetAllCameras(candidates);
                for(int i=0;i<count;++i)
                {
                    Camera candidate=candidates[i];
                    if(!CameraLifetime.DesktopCandidate(candidate, AllowOrthographic && !Stacked) || candidate.targetDisplay!=display) continue;
                    Rect r=candidate.rect;
                    if(r.x!=rect.x || r.y!=rect.y || r.width!=rect.width || r.height!=rect.height) continue;
                    if(Stacked && candidate.name==viewmodelName)
                    {
                        if(child!=null) { Failure="Multiple viewmodel cameras match CameraStack."; return null; }
                        child=candidate;
                        continue;
                    }
                    if(Stacked && candidate.name!=sceneName) continue;
                    if(selected!=null)
                    {
                        Failure="Multiple eligible cameras match CameraViewport.";
                        return null;
                    }
                    selected=candidate;
                }
                if(Stacked && !ViewmodelPass.Compatible(selected,child))
                {
                    Failure="CameraStack requires a named scene and aligned depth-only child with distinct layers.";
                    return null;
                }
                Failure=selected==null?"No eligible camera matches CameraViewport.":null;
                return selected;
            }
            finally { Array.Clear(candidates,0,candidates.Length); }
        }

        public void Revalidate(CameraLifetime cameras)
        {
            var current=cameras.Current;
            Camera child;
            if(current!=null && (!ReferenceEquals(current,Resolve(out child)) || !ReferenceEquals(child,Viewmodel)))
            {
                Viewmodel=null;
                cameras.Clear();
            }
        }
    }
}
