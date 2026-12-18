using System;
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
        readonly PropertyInfo active;
        readonly StereoTaaHistory history;
        ulong lastFrame;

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
            texture=slot.FieldType.GetField("m_HistoryTexture",flags);
            reset=slot.FieldType.GetField("m_ResetHistory",flags);
            active=slot.FieldType.GetProperty("active");
        }

        public StereoTaaHistory Select(Camera camera,ulong generation,ulong frame,int width,int height)
        {
            Behaviour selected=null;
            foreach(Behaviour candidate in camera.GetComponents(type))
            {
                if(candidate==null || !candidate.isActiveAndEnabled) continue;
                if(selected!=null) throw new InvalidOperationException("Multiple post-processing owners on the selected camera.");
                selected=candidate;
            }
            var desktop=selected==null?null:slot.GetValue(selected);
            // Never turn on TAA or create an effect on a loading camera.
            if(desktop==null || (RenderTexture)texture.GetValue(desktop)==null ||
               (bool)reset.GetValue(desktop) || !(bool)active.GetValue(desktop,null))
            {
                Dispose();
                return null;
            }
            if(frame!=lastFrame+1) Dispose();
            history.BeginPair(selected,camera,generation,width,height);
            lastFrame=frame;
            return history;
        }

        public void Dispose() { lastFrame=0; history.Dispose(); }
    }
}
