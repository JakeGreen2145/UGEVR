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
        static readonly Func<object> getPipeline=BindPipelineGetter();

        static Func<object> BindPipelineGetter()
        {
            var property=
                typeof(UnityEngine.Rendering.GraphicsSettings).GetProperty("currentRenderPipeline") ??
                typeof(UnityEngine.Rendering.GraphicsSettings).GetProperty("renderPipelineAsset");
            if(property==null) return null;
            var getter=property.GetGetMethod(false);
            if(getter!=null && getter.IsStatic && !getter.ReturnType.IsValueType)
            {
                try
                {
                    var binder=typeof(ViewmodelPass).GetMethod("BindStaticObjectGetter",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    if(binder!=null)
                        return (Func<object>)binder.MakeGenericMethod(getter.ReturnType).Invoke(null,new object[]{getter});
                }
                catch(Exception) { }
            }
            return delegate { return property.GetValue(null,null); };
        }

        static Func<object> BindStaticObjectGetter<TResult>(System.Reflection.MethodInfo getter)
            where TResult : class
        {
            var typed=(Func<TResult>)Delegate.CreateDelegate(typeof(Func<TResult>),getter);
            return delegate { return typed(); };
        }

        static readonly Camera.CameraCallback ObservePreRender=OnPreRender;
        static CameraState pooledViewmodelState;
        static Camera activeChild;
        static RenderTexture activeTarget;
        static int activeMask;
        static Rect activeRect;
        static Matrix4x4 activeView,activeProjection;
        static bool activeChanged;

        static void OnPreRender(Camera c)
        {
            if(c!=activeChild) return;
            try
            {
                activeChanged|=c.targetTexture!=activeTarget || c.clearFlags!=CameraClearFlags.Depth ||
                               c.cullingMask!=activeMask || !UnityValue.Same(c.rect, activeRect) ||
                               !Same(activeView,c.worldToCameraMatrix) || !Same(activeProjection,c.projectionMatrix);
            }
            catch(Exception) { activeChanged=true; }
        }

        public static bool BuiltIn
        {
            get { return getPipeline!=null && getPipeline()==null; }
        }

        public static bool Compatible(Camera scene,Camera child)
        {
            if(scene==null || child==null) return false;
            var childTransform=child.transform;
            int childMask;
            if(childTransform.parent!=scene.transform ||
               child.targetDisplay!=scene.targetDisplay || !(child.depth>scene.depth) ||
               child.clearFlags!=CameraClearFlags.Depth || (childMask=child.cullingMask)==0 ||
               (childMask & scene.cullingMask)!=0) return false;
            var p=childTransform.localPosition;
            var q=childTransform.localRotation;
            return p.x==0 && p.y==0 && p.z==0 && q.x==0 && q.y==0 && q.z==0 && Math.Abs(q.w)==1;
        }

        static bool Same(Matrix4x4 a,Matrix4x4 b)
        {
            return UnityValue.ExactFiniteMatrixEqual(a, b);
        }

        public static void Render(Camera scene,Camera child,RenderTexture target,Matrix4x4 view,
                                  Matrix4x4 projection,int uiMask)
        {
            int mask;
            if(!BuiltIn || !Compatible(scene,child) || !CameraLifetime.DesktopCandidate(child) ||
               target==null || scene.targetTexture!=target || ((mask=child.cullingMask) & uiMask)!=0)
                throw new InvalidOperationException("Viewmodel camera changed or shares a UI layer.");
            var desktop=child.rect;
            var full=new Rect(0,0,1,1);
            var rented=pooledViewmodelState;
            pooledViewmodelState=null;
            if(rented==null) rented=new CameraState();
            try
            {
            using(var restore=rented.BeginForViewmodel(child))
            {
                child.targetTexture=target;
                child.rect=full;
                child.worldToCameraMatrix=view;
                child.projectionMatrix=projection;
                restore.PrepareEyeCulling();
                var prevChild=activeChild;
                var prevTarget=activeTarget;
                var prevMask=activeMask;
                var prevRect=activeRect;
                var prevView=activeView;
                var prevProjection=activeProjection;
                var prevChanged=activeChanged;
                activeChild=child;
                activeTarget=target;
                activeMask=mask;
                activeRect=full;
                activeView=view;
                activeProjection=projection;
                activeChanged=false;
                bool changed=false;
                Camera.onPreRender+=ObservePreRender;
                try { child.Render(); }
                finally
                {
                    Camera.onPreRender-=ObservePreRender;
                    changed=activeChanged;
                    activeChild=prevChild;
                    activeTarget=prevTarget;
                    activeMask=prevMask;
                    activeRect=prevRect;
                    activeView=prevView;
                    activeProjection=prevProjection;
                    activeChanged=prevChanged;
                }
                restore.VerifyEyeCulling();
                if(changed || !Compatible(scene,child))
                    throw new InvalidOperationException("Viewmodel camera changed during eye rendering.");
            }
            }
            finally
            {
                if(pooledViewmodelState==null) pooledViewmodelState=rented;
            }
            if(!CameraLifetime.DesktopCandidate(child) || !UnityValue.Same(child.rect, desktop))
                throw new InvalidOperationException("Viewmodel camera did not return to the desktop.");
        }
    }
}
