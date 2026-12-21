using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;

namespace Ugevr
{
    // Only this inspected stack initializes m_Taa on every OnPreCull and
    // calls the supplied projection delegate with offsets in pixel units.
    internal sealed class OuterTaaAdapter : IDisposable
    {
        const string Digest="ce30bc71c71b2b7455dc6d2fb98a36fc79dbbe78f6d8701e71587fd358b5c6f5";
        readonly Type type;
        readonly FieldInfo slot,texture,reset;
        readonly FieldInfo smaa,fxaa,profile;
        readonly Func<object,object> getSlot,getSmaa,getFxaa;
        readonly Func<object,UnityEngine.Object> getProfile;
        readonly Func<object,RenderTexture> getTexture;
        readonly Func<object,bool> getReset;
        readonly Func<object,bool> active,smaaActive,fxaaActive;
        readonly List<Component> componentScratch=new List<Component>(4);
        readonly StereoTaaHistory history;
        ulong lastFrame,historyPairs;
        Behaviour observed;
        string left,right;
        bool isolated;

        public OuterTaaAdapter()
        {
            type=Type.GetType("UnityEngine.PostProcessing.PostProcessingBehaviour, Assembly-CSharp-firstpass",true);
            using(var sha=SHA256.Create())
            using(var stream=File.OpenRead(type.Assembly.Location))
                if(type.Module.ModuleVersionId!=new Guid("b429b490-3062-4760-8a79-df71bad3cdec") ||
                   BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant()!=Digest)
                    throw new InvalidOperationException("Unsupported Outer Wilds post-processing build.");
            history=new StereoTaaHistory(type);
            const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
            slot=type.GetField("m_Taa",flags);
            smaa=type.GetField("m_Smaa",flags);
            fxaa=type.GetField("m_Fxaa",flags);
            profile=type.GetField("profile");
            texture=slot.FieldType.GetField("m_HistoryTexture",flags);
            reset=slot.FieldType.GetField("m_ResetHistory",flags);
            var activeProp=slot.FieldType.GetProperty("active");
            active=activeProp==null?null:SrpReflection.BindGetter<bool>(slot.FieldType,activeProp);
            var smaaActiveProp=smaa==null?null:smaa.FieldType.GetProperty("active");
            smaaActive=smaaActiveProp==null?null:SrpReflection.BindGetter<bool>(smaa.FieldType,smaaActiveProp);
            var fxaaActiveProp=fxaa==null?null:fxaa.FieldType.GetProperty("active");
            fxaaActive=fxaaActiveProp==null?null:SrpReflection.BindGetter<bool>(fxaa.FieldType,fxaaActiveProp);
            getSlot=StereoTaaHistory.TryBindFieldGetter<object>(type,slot);
            getSmaa=StereoTaaHistory.TryBindFieldGetter<object>(type,smaa);
            getFxaa=StereoTaaHistory.TryBindFieldGetter<object>(type,fxaa);
            getProfile=StereoTaaHistory.TryBindFieldGetter<UnityEngine.Object>(type,profile);
            getTexture=StereoTaaHistory.TryBindFieldGetter<RenderTexture>(slot.FieldType,texture);
            getReset=StereoTaaHistory.TryBindFieldGetter<bool>(slot.FieldType,reset);
        }

        public StereoTaaHistory Select(Camera camera,ulong generation,ulong frame,int width,int height)
        {
            Behaviour selected=null;
            componentScratch.Clear();
            try
            {
                camera.GetComponents(type,componentScratch);
                for(int i=0;i<componentScratch.Count;i++)
                {
                    var candidate=componentScratch[i] as Behaviour;
                    if(candidate==null || !candidate.isActiveAndEnabled) continue;
                    if(selected!=null) throw new InvalidOperationException("Multiple post-processing owners on the selected camera.");
                    selected=candidate;
                }
            }
            finally { componentScratch.Clear(); }
            left=right=null;
            isolated=false;
            observed=selected;
            var desktop=selected==null?null:(getSlot!=null?getSlot(selected):slot.GetValue(selected));
            // Never turn on TAA or create an effect on a loading camera.
            if(desktop==null || (getTexture!=null?getTexture(desktop):(RenderTexture)texture.GetValue(desktop))==null ||
               (getReset!=null?getReset(desktop):(bool)reset.GetValue(desktop)) || active==null || !active(desktop))
            {
                Dispose();
                return null;
            }
            if(frame!=lastFrame+1) Dispose();
            history.BeginPair(selected,camera,generation,width,height);
            lastFrame=frame;
            return history;
        }

        bool Enabled(FieldInfo field,Func<object,object> fieldGetter,Func<object,bool> activeGetter)
        {
            if(field==null || activeGetter==null) return false;
            var value=fieldGetter!=null?fieldGetter(observed):field.GetValue(observed);
            return value!=null && activeGetter(value);
        }

        // Capture-only. Read the retained effect flags before restoring the
        // desktop slot. A disagreement is evidence of an inconclusive pair.
        public void Observe(int eye)
        {
            string method="none";
            try
            {
                if(observed!=null && observed.isActiveAndEnabled && (getProfile!=null?getProfile(observed):(UnityEngine.Object)profile.GetValue(observed))!=null)
                {
                    bool temporal=Enabled(slot,getSlot,active),spatial=Enabled(smaa,getSmaa,smaaActive),fast=Enabled(fxaa,getFxaa,fxaaActive);
                    method=(temporal && (spatial || fast)) || (spatial && fast) ? "ambiguous" :
                        temporal?"taa":spatial?"smaa":fast?"fxaa":"none";
                }
            }
            catch(Exception) { method="unavailable"; }
            if(eye==0) left=method; else right=method;
        }

        public void CommitPair()
        {
            history.CommitPair();
            isolated=true;
            ++historyPairs;
        }

        public string CaptureJson()
        {
            string method=left!=null && left==right?left:"unconfirmed";
            return ",\"antiAliasing\":{\"method\":\""+method+"\",\"isolated\":"+(isolated?"true":"false")+
                ",\"historyPairs\":"+historyPairs.ToString(System.Globalization.CultureInfo.InvariantCulture)+"}";
        }

        public void Dispose() { lastFrame=0; history.Dispose(); }
    }
}
