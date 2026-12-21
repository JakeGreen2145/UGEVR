using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // Built-in post-processing stack v1. The caller selects a known build.
    // Never copy the desktop component or its temporary texture references.
    internal sealed class StereoTaaHistory : IDisposable
    {
        readonly FieldInfo slot,project,texture,index,reset;
        readonly MethodInfo disable;
        readonly Func<object,object> getSlot;
        readonly Action<object,object> setSlot;
        readonly Func<object,Func<Vector2,Matrix4x4>> getProject;
        readonly Action<object,Func<Vector2,Matrix4x4>> setProject;
        readonly Func<object,RenderTexture> getTexture;
        readonly Action<object,RenderTexture> setTexture;
        readonly Func<object,int> getIndex;
        readonly Func<object,bool> getReset;
        readonly Action<object> invokeDisable;
        readonly Func<object> createEye;
        readonly object[] eyes=new object[2];
        readonly RenderTexture[] retained=new RenderTexture[2];
        readonly int[] samples=new int[2];
        readonly Func<Vector2,Matrix4x4> jitter;
        readonly Camera.CameraCallback observeCallback;
        object owner,desktop;
        Camera camera;
        ulong generation,currentPassId;
        int width,height,next,calls,previous;
        bool pending,inside,verified,discard,passActive;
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
            var ctor=type.GetConstructor(Type.EmptyTypes);
            if(disable==null || disable.IsStatic || disable.ReturnType!=typeof(void) ||
               ctor==null || slot.IsInitOnly || project.IsInitOnly)
                throw new InvalidOperationException("Unsupported temporal component lifetime.");
            getSlot=TryBindFieldGetter<object>(behaviourType,slot);
            setSlot=TryBindFieldSetter<object>(behaviourType,slot);
            getProject=TryBindFieldGetter<Func<Vector2,Matrix4x4>>(behaviourType,project);
            setProject=TryBindFieldSetter<Func<Vector2,Matrix4x4>>(behaviourType,project);
            getTexture=TryBindFieldGetter<RenderTexture>(type,texture);
            setTexture=TryBindFieldSetter<RenderTexture>(type,texture);
            getIndex=TryBindFieldGetter<int>(type,index);
            getReset=TryBindFieldGetter<bool>(type,reset);
            invokeDisable=TryBindVoidAction(type,disable);
            createEye=TryBindCreate(ctor);
            jitter=Project;
            observeCallback=Observe;
        }

        internal static Func<object,T> TryBindFieldGetter<T>(Type ownerType,FieldInfo field)
        {
            if(field==null || field.IsStatic || !typeof(T).IsAssignableFrom(field.FieldType) ||
               (field.FieldType.IsValueType && field.FieldType!=typeof(T))) return null;
            try
            {
                var method=new DynamicMethod("UgevrTaaGet_"+field.Name,typeof(T),new[]{typeof(object)},
                    typeof(StereoTaaHistory).Module,true);
                var il=method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,ownerType);
                il.Emit(OpCodes.Ldfld,field);
                il.Emit(OpCodes.Ret);
                return (Func<object,T>)method.CreateDelegate(typeof(Func<object,T>));
            }
            catch { return null; }
        }

        static Action<object,T> TryBindFieldSetter<T>(Type ownerType,FieldInfo field)
        {
            if(field==null || field.IsStatic || field.IsInitOnly ||
               (field.FieldType.IsValueType && field.FieldType!=typeof(T))) return null;
            try
            {
                var method=new DynamicMethod("UgevrTaaSet_"+field.Name,typeof(void),new[]{typeof(object),typeof(T)},
                    typeof(StereoTaaHistory).Module,true);
                var il=method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,ownerType);
                il.Emit(OpCodes.Ldarg_1);
                if(field.FieldType!=typeof(T)) il.Emit(OpCodes.Castclass,field.FieldType);
                il.Emit(OpCodes.Stfld,field);
                il.Emit(OpCodes.Ret);
                return (Action<object,T>)method.CreateDelegate(typeof(Action<object,T>));
            }
            catch { return null; }
        }

        static Action<object> TryBindVoidAction(Type ownerType,MethodInfo target)
        {
            if(target==null || target.IsStatic) return null;
            try
            {
                var method=new DynamicMethod("UgevrTaaCall_"+target.Name,typeof(void),new[]{typeof(object)},
                    typeof(StereoTaaHistory).Module,true);
                var il=method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,ownerType);
                il.Emit(OpCodes.Callvirt,target);
                il.Emit(OpCodes.Ret);
                return (Action<object>)method.CreateDelegate(typeof(Action<object>));
            }
            catch { return null; }
        }

        static Func<object> TryBindCreate(ConstructorInfo ctor)
        {
            try
            {
                var method=new DynamicMethod("UgevrTaaNew",typeof(object),Type.EmptyTypes,
                    typeof(StereoTaaHistory).Module,true);
                var il=method.GetILGenerator();
                il.Emit(OpCodes.Newobj,ctor);
                il.Emit(OpCodes.Ret);
                return (Func<object>)method.CreateDelegate(typeof(Func<object>));
            }
            catch { return null; }
        }

        object ReadSlot(object target) { return getSlot!=null?getSlot(target):slot.GetValue(target); }
        void WriteSlot(object target,object value) { if(setSlot!=null) setSlot(target,value); else slot.SetValue(target,value); }
        Func<Vector2,Matrix4x4> ReadProject(object target) { return getProject!=null?getProject(target):(Func<Vector2,Matrix4x4>)project.GetValue(target); }
        void WriteProject(object target,Func<Vector2,Matrix4x4> value) { if(setProject!=null) setProject(target,value); else project.SetValue(target,value); }
        RenderTexture ReadTexture(object target) { return getTexture!=null?getTexture(target):(RenderTexture)texture.GetValue(target); }
        void WriteTexture(object target,RenderTexture value) { if(setTexture!=null) setTexture(target,value); else texture.SetValue(target,value); }
        int ReadIndex(object target) { return getIndex!=null?getIndex(target):(int)index.GetValue(target); }
        bool ReadReset(object target) { return getReset!=null?getReset(target):(bool)reset.GetValue(target); }

        // A verified eye can still lose its GPU allocation or have its
        // component reset while another camera renders. Never feed one
        // surviving history into a pair with a freshly reset sibling.
        bool Intact(int eye)
        {
            var held=retained[eye];
            return held!=null && held.IsCreated() && held.width==width && held.height==height &&
                   held!=ReadTexture(desktop) &&
                   ReferenceEquals(held,ReadTexture(eyes[eye])) &&
                   samples[eye]==ReadIndex(eyes[eye]) && !ReadReset(eyes[eye]);
        }

        public bool BeginPair(object behaviour,Camera selected,ulong epoch,int w,int h)
        {
            if(inside || selected==null || epoch==0 || w<=0 || h<=0 || !slot.DeclaringType.IsInstanceOfType(behaviour))
                throw new InvalidOperationException("Invalid temporal pair selection.");
            var current=ReadSlot(behaviour);
            if(current==null || ReadProject(behaviour)!=null)
                throw new InvalidOperationException("Temporal component unavailable or projection delegate already owned.");
            if(pending || !ReferenceEquals(owner,behaviour) || !ReferenceEquals(current,desktop) ||
               camera!=selected || generation!=epoch || width!=w || height!=h ||
               !Intact(0) || !Intact(1))
            {
                Dispose();
                owner=behaviour; desktop=current; camera=selected;
                generation=epoch; width=w; height=h;
                eyes[0]=createEye!=null?createEye():Activator.CreateInstance(slot.FieldType);
                eyes[1]=createEye!=null?createEye():Activator.CreateInstance(slot.FieldType);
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

        public struct Pass : IDisposable
        {
            readonly StereoTaaHistory history;
            readonly ulong id;
            internal Pass(StereoTaaHistory history,ulong id) { this.history=history; this.id=id; }
            public void Dispose()
            {
                if(history!=null) history.EndEyePass(id);
            }
        }

        void EndEyePass(ulong id)
        {
            if(!passActive || id!=currentPassId) return;
            passActive=false;
            EndEye();
        }

        public Pass BeginEye(int eye,Matrix4x4 projection)
        {
            if(!pending || inside || discard || eye!=next || eye>1 || camera==null ||
               !ReferenceEquals(ReadSlot(owner),desktop) || ReadProject(owner)!=null)
                throw new InvalidOperationException("Temporal eye order or ownership changed.");
            if(!ReferenceEquals(retained[eye],null) && !Intact(eye))
            {
                Dispose();
                throw new InvalidOperationException("Temporal history changed before eye rendering.");
            }
            original=camera.nonJitteredProjectionMatrix;
            transparent=camera.useJitteredProjectionMatrixForTransparentRendering;
            stable=projection;
            previous=ReadIndex(eyes[next]);
            previousTexture=ReadTexture(eyes[next]);
            retained[eye]=null;
            calls=renders=0; verified=false; inside=true;
            try
            {
                WriteSlot(owner,eyes[next]);
                WriteProject(owner,jitter);
                Camera.onPreRender+=observeCallback;
                ++currentPassId;
                passActive=true;
                return new Pass(this,currentPassId);
            }
            catch { passActive=false; EndEye(); throw; }
        }

        public void VerifyEye()
        {
            if(!inside || discard || verified || calls!=1 || renders!=1 ||
               !ReferenceEquals(ReadSlot(owner),eyes[next]) || !ReferenceEquals(ReadProject(owner),jitter))
                throw new InvalidOperationException("Temporal eye callback missing, duplicated, mismatched or replaced.");
            var history=ReadTexture(eyes[next]);
            int advanced=ReadIndex(eyes[next]);
            if(history==null || !history.IsCreated() || history.width!=width || history.height!=height ||
               history==previousTexture || history==ReadTexture(desktop) ||
               history==ReadTexture(eyes[1-next]) || ReadReset(eyes[next]) ||
               advanced!=(previous+1)%8 || (next==1 && advanced!=ReadIndex(eyes[0])))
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
                try { if(ReferenceEquals(ReadProject(owner),jitter)) WriteProject(owner,null); }
                finally { if(ReferenceEquals(ReadSlot(owner),eyes[next])) WriteSlot(owner,desktop); }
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
            if(camera==null || !ReferenceEquals(ReadSlot(owner),desktop) || ReadProject(owner)!=null ||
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
            var held=ReadTexture(value);
            // Neither a foreign replacement nor a borrowed desktop texture
            // belongs to the eye component's temporary pool cleanup.
            var current=ReadSlot(owner);
            if(held!=null && ((!ReferenceEquals(verifiedTexture,null) && !ReferenceEquals(verifiedTexture,held)) ||
                held==ReadTexture(desktop) ||
                (current!=null && held==ReadTexture(current))))
                WriteTexture(value,null);
            else if(held!=null && eyes[1-eye]!=null && held==ReadTexture(eyes[1-eye]))
            {
                // Release the shared handle once, through its verified owner
                // when known, even if the other eye failed before VerifyEye.
                WriteTexture(ReferenceEquals(verifiedTexture,null)?value:eyes[1-eye],null);
            }
            if(invokeDisable!=null) invokeDisable(value);
            else disable.Invoke(value,null);
        }

        public void Dispose()
        {
            if(inside) { discard=true; return; }
            try { try { Release(0); } finally { Release(1); } }
            finally { pending=discard=false; owner=desktop=null; camera=null; }
        }
    }
}
