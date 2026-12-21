using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // Built-in post-processing stack v1. The caller selects a known build.
    // Never copy the desktop component or its temporary texture references.
    internal sealed class StereoTaaHistory : IDisposable
    {
        readonly FieldInfo slot,project,texture,index,reset;
        readonly MethodInfo disable;
        readonly object[] eyes=new object[2];
        readonly RenderTexture[] retained=new RenderTexture[2];
        readonly int[] samples=new int[2];
        readonly Func<Vector2,Matrix4x4> jitter;
        readonly Camera.CameraCallback observeCallback;
        object owner,desktop;
        Camera camera;
        ulong generation;
        int width,height,next,calls,previous;
        bool pending,inside,verified,discard;
        Matrix4x4 stable,original,expected;
        RenderTexture previousTexture;
        int renders;
        Vector2 sample;
        bool transparent;

        static FieldInfo Field(Type type,string name,Type expected)
        {
            var field=type.GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.DeclaredOnly);
            if(field==null || (expected!=null && field.FieldType!=expected))
                throw new InvalidOperationException("Unsupported temporal field: "+type.FullName+"."+name);
            return field;
        }

        public StereoTaaHistory(Type behaviourType)
        {
            slot=Field(behaviourType,"m_Taa",null);
            project=Field(behaviourType,"jitteredMatrixFunc",typeof(Func<Vector2,Matrix4x4>));
            var type=slot.FieldType;
            texture=Field(type,"m_HistoryTexture",typeof(RenderTexture));
            index=Field(type,"m_SampleIndex",typeof(int));
            reset=Field(type,"m_ResetHistory",typeof(bool));
            disable=type.GetMethod("OnDisable",Type.EmptyTypes);
            if(disable==null || disable.IsStatic || disable.ReturnType!=typeof(void) ||
               type.GetConstructor(Type.EmptyTypes)==null || slot.IsInitOnly || project.IsInitOnly)
                throw new InvalidOperationException("Unsupported temporal component lifetime.");
            jitter=Project;
            observeCallback=Observe;
        }

        // A verified eye can still lose its GPU allocation or have its
        // component reset while another camera renders. Never feed one
        // surviving history into a pair with a freshly reset sibling.
        bool Intact(int eye)
        {
            var held=retained[eye];
            return held!=null && held.IsCreated() && held.width==width && held.height==height &&
                   held!=(RenderTexture)texture.GetValue(desktop) &&
                   ReferenceEquals(held,texture.GetValue(eyes[eye])) &&
                   samples[eye]==(int)index.GetValue(eyes[eye]) && !(bool)reset.GetValue(eyes[eye]);
        }

        public bool BeginPair(object behaviour,Camera selected,ulong epoch,int w,int h)
        {
            if(inside || selected==null || epoch==0 || w<=0 || h<=0 || !slot.DeclaringType.IsInstanceOfType(behaviour))
                throw new InvalidOperationException("Invalid temporal pair selection.");
            var current=slot.GetValue(behaviour);
            if(current==null || project.GetValue(behaviour)!=null)
                throw new InvalidOperationException("Temporal component unavailable or projection delegate already owned.");
            if(pending || !ReferenceEquals(owner,behaviour) || !ReferenceEquals(current,desktop) ||
               camera!=selected || generation!=epoch || width!=w || height!=h ||
               !Intact(0) || !Intact(1))
            {
                Dispose();
                owner=behaviour; desktop=current; camera=selected;
                generation=epoch; width=w; height=h;
                eyes[0]=Activator.CreateInstance(slot.FieldType);
                eyes[1]=Activator.CreateInstance(slot.FieldType);
            }
            pending=true;
            next=0;
            return true;
        }

        Matrix4x4 Project(Vector2 offset)
        {
            ++calls;
            if(next==0) sample=offset;
            // Report faults outside the game's callback. Unity may catch an
            // exception and continue rendering an otherwise incomplete pair.
            if(!inside || calls!=1 || !(Math.Abs(offset.x)<=1 && Math.Abs(offset.y)<=1) ||
               offset.x!=sample.x || offset.y!=sample.y)
            {
                discard=true;
                return stable;
            }
            var result=stable;
            result[0,2]+=2*offset.x/width;
            result[1,2]+=2*offset.y/height;
            expected=result;
            return result;
        }

        void Observe(Camera rendering)
        {
            if(rendering==null || rendering!=camera) return;
            ++renders;
            try
            {
                var applied=rendering.projectionMatrix;
                var baseline=rendering.nonJitteredProjectionMatrix;
                if(calls!=1) discard=true;
                for(int i=0;i<16;i++)
                    if(applied[i]!=expected[i] || baseline[i]!=stable[i]) discard=true;
            }
            catch(Exception) { discard=true; }
        }

        sealed class Pass : IDisposable
        {
            StereoTaaHistory history;
            public Pass(StereoTaaHistory history) { this.history=history; }
            public void Dispose()
            {
                var value=history;
                history=null;
                if(value!=null) value.EndEye();
            }
        }

        public IDisposable BeginEye(int eye,Matrix4x4 projection)
        {
            if(!pending || inside || discard || eye!=next || eye>1 || camera==null ||
               !ReferenceEquals(slot.GetValue(owner),desktop) || project.GetValue(owner)!=null)
                throw new InvalidOperationException("Temporal eye order or ownership changed.");
            if(!ReferenceEquals(retained[eye],null) && !Intact(eye))
            {
                Dispose();
                throw new InvalidOperationException("Temporal history changed before eye rendering.");
            }
            original=camera.nonJitteredProjectionMatrix;
            transparent=camera.useJitteredProjectionMatrixForTransparentRendering;
            stable=projection;
            previous=(int)index.GetValue(eyes[next]);
            previousTexture=(RenderTexture)texture.GetValue(eyes[next]);
            retained[eye]=null;
            calls=renders=0; verified=false; inside=true;
            try
            {
                slot.SetValue(owner,eyes[next]);
                project.SetValue(owner,jitter);
                Camera.onPreRender+=observeCallback;
                return new Pass(this);
            }
            catch { EndEye(); throw; }
        }

        public void VerifyEye()
        {
            if(!inside || discard || verified || calls!=1 || renders!=1 ||
               !ReferenceEquals(slot.GetValue(owner),eyes[next]) || !ReferenceEquals(project.GetValue(owner),jitter))
                throw new InvalidOperationException("Temporal eye callback missing, duplicated, mismatched or replaced.");
            var history=(RenderTexture)texture.GetValue(eyes[next]);
            int advanced=(int)index.GetValue(eyes[next]);
            if(history==null || !history.IsCreated() || history.width!=width || history.height!=height ||
               history==previousTexture || history==(RenderTexture)texture.GetValue(desktop) ||
               history==(RenderTexture)texture.GetValue(eyes[1-next]) || (bool)reset.GetValue(eyes[next]) ||
               advanced!=(previous+1)%8 || (next==1 && advanced!=(int)index.GetValue(eyes[0])))
                throw new InvalidOperationException("Temporal history missing, aliased or out of step.");
            retained[next]=history;
            samples[next]=advanced;
            verified=true;
        }

        void EndEye()
        {
            Camera.onPreRender-=observeCallback;
            previousTexture=null;
            try
            {
                try { if(ReferenceEquals(project.GetValue(owner),jitter)) project.SetValue(owner,null); }
                finally { if(ReferenceEquals(slot.GetValue(owner),eyes[next])) slot.SetValue(owner,desktop); }
            }
            finally
            {
                try
                {
                    if(camera!=null)
                    {
                        try { camera.nonJitteredProjectionMatrix=original; }
                        finally { camera.useJitteredProjectionMatrixForTransparentRendering=transparent; }
                    }
                }
                finally
                {
                    inside=false;
                    if(discard || !verified) Dispose();
                    else ++next;
                }
            }
        }

        public void CommitPair()
        {
            if(!pending || inside || next!=2 || discard)
                throw new InvalidOperationException("Both temporal eyes must complete before committing history.");
            if(camera==null || !ReferenceEquals(slot.GetValue(owner),desktop) || project.GetValue(owner)!=null ||
               !Intact(0) || !Intact(1))
            {
                Dispose();
                throw new InvalidOperationException("Temporal history or ownership changed before pair commit.");
            }
            pending=false;
        }

        void Release(int eye)
        {
            var value=eyes[eye];
            eyes[eye]=null;
            var verifiedTexture=retained[eye];
            retained[eye]=null;
            if(value==null) return;
            var held=(RenderTexture)texture.GetValue(value);
            // Neither a foreign replacement nor a borrowed desktop texture
            // belongs to the eye component's temporary pool cleanup.
            var current=slot.GetValue(owner);
            if(held!=null && ((!ReferenceEquals(verifiedTexture,null) && !ReferenceEquals(verifiedTexture,held)) ||
                held==(RenderTexture)texture.GetValue(desktop) ||
                (current!=null && held==(RenderTexture)texture.GetValue(current))))
                texture.SetValue(value,null);
            else if(held!=null && eyes[1-eye]!=null && held==(RenderTexture)texture.GetValue(eyes[1-eye]))
            {
                // Release the shared handle once, through its verified owner
                // when known, even if the other eye failed before VerifyEye.
                texture.SetValue(ReferenceEquals(verifiedTexture,null)?value:eyes[1-eye],null);
            }
            disable.Invoke(value,null);
        }

        public void Dispose()
        {
            if(inside) { discard=true; return; }
            try { try { Release(0); } finally { Release(1); } }
            finally { pending=discard=false; owner=desktop=null; camera=null; }
        }
    }
}
