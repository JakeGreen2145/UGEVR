using System;

namespace Ugevr
{
    internal static class UnityPipelineAccess
    {
        // Newer engines expose the effective asset including quality
        // overrides. The older Built-in player only has renderPipelineAsset.
        internal static readonly Func<object> GetPipeline = BindPipelineGetter();

        // Built-in legitimately has no asset. Some guards need to distinguish
        // that case from a getter that failed during a pipeline transition.
        internal static bool TryRead(Func<object> provider, out object asset)
        {
            try { asset = provider == null ? null : provider(); return true; }
            catch { asset = null; return false; }
        }

        internal static object Read(Func<object> provider)
        {
            object asset;
            TryRead(provider, out asset);
            return asset;
        }

        internal static bool IsCurrent(object pipelineAsset)
        {
            if (GetPipeline == null) return true;
            object active;
            return TryRead(GetPipeline, out active) && ReferenceEquals(pipelineAsset, active);
        }

        internal static Type FindLoadedType(string fullName)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; ++i)
            {
                try
                {
                    var t = assemblies[i].GetType(fullName, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        internal static Type GraphicsSettingsType
        {
            get
            {
#if UGEVR_UNITY52
                return null;
#else
                return typeof(UnityEngine.Rendering.GraphicsSettings);
#endif
            }
        }

        static Func<object> BindPipelineGetter()
        {
            var settings = GraphicsSettingsType;
            if (settings == null) return null;
            var property = settings.GetProperty("currentRenderPipeline") ?? settings.GetProperty("renderPipelineAsset");
            if(property==null) return null;
            var getter=property.GetGetMethod(false);
            if(getter!=null && getter.IsStatic && !getter.ReturnType.IsValueType)
            {
                try
                {
                    var binder=typeof(UnityPipelineAccess).GetMethod("BindStaticObjectGetter",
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
    }
}
