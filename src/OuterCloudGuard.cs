using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // In this build the entire callback deactivates one detached cloud object.
    // A missing serialized reference and a destroyed Unity wrapper are distinct.
    internal sealed class OuterCloudGuard : IDisposable
    {
        const string Digest="0ef96f7ff2c37ff95012bb881c760c28e0fa2f60731945c61b7cc6b30deace87";
        const string Owner="dev.codex.unityvrinjector.outercloud.v1";
        static OuterCloudGuard installed;
        readonly Harmony harmony=new Harmony(Owner);
        readonly MethodInfo target;
        readonly FieldInfo field;
        readonly Func<bool> enabled;
        readonly Action<string> log;

        OuterCloudGuard(Type type,Func<bool> enabled,Action<string> log)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
            target=type.GetMethod("OnDisable",flags,null,Type.EmptyTypes,null);
            field=type.GetField("_outerCloudTransform",flags);
            if(target==null || target.ReturnType!=typeof(void) || field==null || field.FieldType!=typeof(Transform))
                throw new InvalidOperationException("Unexpected Outer Wilds cloud callback.");
            this.enabled=enabled;
            this.log=log;
        }

        internal static OuterCloudGuard Install(Func<bool> enabled,Action<string> log)
        {
            if(installed!=null) throw new InvalidOperationException("Cloud guard already active.");
            var type=Type.GetType("QuantumMoon, Assembly-CSharp",true);
            using(var sha=SHA256.Create())
            using(var stream=File.OpenRead(type.Assembly.Location))
            {
                string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                if(hash!=Digest || type.Module.ModuleVersionId!=new Guid("995fa289-c662-4f44-9176-33f00ebf2052"))
                    throw new InvalidOperationException("Unsupported Outer Wilds assembly for cloud guard.");
            }
            var guard=new OuterCloudGuard(type,enabled,log);
            var prefix=typeof(OuterCloudGuard).GetMethod("BeforeDisable",BindingFlags.Static|BindingFlags.NonPublic);
            guard.harmony.Patch(guard.target,prefix:new HarmonyMethod(prefix));
            installed=guard;
            log("OUTER_CLOUD_GUARD installed sha256="+Digest);
            return guard;
        }

        internal static bool AlreadyDestroyed(Transform cloud)
        {
            return !System.Object.ReferenceEquals(cloud,null) && cloud==null;
        }

        static bool BeforeDisable(object __instance)
        {
            var guard=installed;
            if(guard==null || !guard.enabled()) return true;
            var cloud=(Transform)guard.field.GetValue(__instance);
            if(!AlreadyDestroyed(cloud)) return true;
            guard.log("OUTER_CLOUD_GUARD skipped destroyed detached cloud");
            return false;
        }

        public void Dispose()
        {
            if(installed!=this) return;
            installed=null;
            harmony.Unpatch(target,HarmonyPatchType.Prefix,Owner);
            log("OUTER_CLOUD_GUARD removed");
        }
    }
}
