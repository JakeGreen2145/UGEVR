using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // XRLayout.AddPass takes ownership of each XRPass independently. A
    // partially registered multi-pass pair must only release its local tail.
    internal sealed class XrLayoutPasses : IDisposable
    {
        readonly object[] passes;
        readonly Action<object, object> register;
        readonly Action<object> release;
        int count, transferred;
        bool registering;
        int consumed;

        internal void ObserveStart(object pass)
        {
            for (int i = 0; i < transferred; ++i)
                if (ReferenceEquals(passes[i], pass)) consumed |= 1 << i;
        }

        internal bool Consumed => Complete && consumed == (1 << passes.Length) - 1;

        internal XrLayoutPasses(bool singlePass, Action<object, object> register, Action<object> release)
        {
            passes = new object[singlePass ? 1 : 2];
            this.register = register;
            this.release = release;
        }

        internal bool Complete => transferred == passes.Length;

        internal void Build(XrLayoutBindings bindings, RenderTexture left, RenderTexture right,
            RenderTexture array, RenderTargetIdentifier arrayId,
            Matrix4x4 leftProjection, Matrix4x4 leftView, Mesh leftMesh,
            Matrix4x4 rightProjection, Matrix4x4 rightView, Mesh rightMesh)
        {
            bool single = passes.Length == 1;
            var first = bindings.Create(single ? array : left,
                single ? arrayId : new RenderTargetIdentifier(left), 0, single);
            Own(first);
            var viewport = new Rect(0, 0, left.width, left.height);
            bindings.AddView(first, leftProjection, leftView, viewport, leftMesh, 0);
            var last = first;
            if (!single)
            {
                bindings.Validate(first, 1);
                last = bindings.Create(right, new RenderTargetIdentifier(right), 1, true);
                Own(last);
            }
            bindings.AddView(last, rightProjection, rightView, viewport, rightMesh, single ? 1 : 0);
            bindings.Validate(last, single ? 2 : 1);
        }

        internal void Own(object pass)
        {
            if (pass == null || count == passes.Length || (count != 0 && ReferenceEquals(pass, passes[0])) ||
                registering || transferred != 0)
                throw new InvalidOperationException("Invalid XR pass ownership.");
            passes[count++] = pass;
        }

        internal void Register(object layout)
        {
            // A second AddCamera callback must not enqueue a borrowed pass twice.
            if (registering || transferred != 0 || count != passes.Length) return;
            registering = true;
            try
            {
                while (transferred < count)
                {
                    register(layout, passes[transferred]);
                    ++transferred;
                }
            }
            finally { registering = false; }
        }

        public void Dispose()
        {
            while (count > 0)
            {
                var pass = passes[--count];
                passes[count] = null;
                if (count >= transferred)
                {
                    try { release(pass); }
                    catch { } // A failed Release must not strand another local pass.
                }
            }
            consumed = transferred = 0;
        }
    }

    // AddCamera runs after the pipeline has acquired its layout. Only close a
    // borrowed layout if the pipeline failed to reach its own EndLayout.
    internal sealed class XrLayoutScope : IDisposable
    {
        readonly Action end;
        bool open;
        internal bool Ended { get; private set; }
        internal XrLayoutScope(Action end) { this.end = end; }
        internal void Enter() { open = true; Ended = false; }
        internal void OnEnd()
        {
            if (open) Ended = true;
            open = false;
        }

        public void Dispose()
        {
            if (!open) return;
            open = false;
            end();
        }
    }

    // Keep the SRP package types out of the plugin's static references. Close the
    // generic builder once so even the large culling struct never crosses a box.
    internal abstract class XrLayoutBindings
    {
        protected const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        protected const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        internal MethodInfo AddCamera, EndLayout;
        internal MethodInfo[] Starts;
        internal XrLayoutScope Scope;
        internal Func<float> ViewportScale;

        internal static bool ViewportAvailable(Func<float> read)
        {
            try
            {
                float scale = read();
                return scale > 0 && scale < float.PositiveInfinity;
            }
            catch { return false; }
        }

        internal static MethodInfo RequireHook(MethodInfo method)
        {
            if (method == null || method.ReturnType != typeof(void) || method.ContainsGenericParameters ||
                !method.DeclaringType.IsClass || method.IsAbstract || method.GetMethodBody() == null)
                throw new InvalidOperationException("xr_unsafe_patch_target");
            return method;
        }

        static MethodInfo[] FindStarts(Type pass)
        {
            var starts = new System.Collections.Generic.List<MethodInfo>();
            foreach (var method in pass.GetMethods(Instance))
            {
                if (method.Name != "StartSinglePass" || method.ReturnType != typeof(void)) continue;
                var args = method.GetParameters();
                if (args.Length != 1) continue;
                string name = args[0].ParameterType.FullName;
                if (name == "UnityEngine.Rendering.CommandBuffer" || name == "UnityEngine.Rendering.RasterCommandBuffer")
                    starts.Add(RequireHook(method));
            }
            if (starts.Count == 0) throw new MissingMethodException(pass.FullName, "StartSinglePass");
            return starts.ToArray();
        }

        internal abstract void Register(object layout, Camera camera, object pass);
        internal abstract void Release(object pass);
        internal abstract void Cull(Camera camera, Matrix4x4 view, Matrix4x4 projection, float separation,
            bool stripShadows, bool stripProbes);
        internal abstract object Create(RenderTexture target, RenderTargetIdentifier id, int eye, bool last);
        internal abstract void AddView(object pass, Matrix4x4 projection, Matrix4x4 view, Rect viewport, Mesh mesh, int slice);
        internal abstract void Validate(object pass, int views);

        protected static MethodInfo Require(Type type, string name, BindingFlags flags, Type result, params Type[] args)
        {
            var method = type.GetMethod(name, flags | BindingFlags.ExactBinding, null, args, null);
            if (method == null || method.ReturnType != result || method.ContainsGenericParameters)
                throw new MissingMethodException(type.FullName, name);
            return method;
        }

        internal static XrLayoutBindings Bind(Type system, Type layout, Type pass, Type info, Type view,
            Type cull, Type universalPass)
        {
            if (!layout.IsClass || !pass.IsClass || !info.IsValueType || !view.IsValueType || !cull.IsValueType ||
                (universalPass != null && !pass.IsAssignableFrom(universalPass)))
                throw new InvalidOperationException("xr_type_mismatch");
            Require(system, "NewLayout", Static, layout);
            var end = Require(system, "EndLayout", Static, typeof(void));
            var add = Require(layout, "AddCamera", Instance, typeof(void), typeof(Camera), typeof(bool));
            var starts = FindStarts(pass);
            var factory = Require(universalPass ?? pass, universalPass == null ? "CreateDefault" : "Create",
                Static, pass, info);
            var builder = BuilderType().MakeGenericType(layout, pass, info, view, cull);
            var result = (XrLayoutBindings)Activator.CreateInstance(builder, system, factory);
            result.AddCamera = RequireHook(add);
            result.Starts = starts;
            result.EndLayout = RequireHook(end);
            result.Scope = new XrLayoutScope((Action)Delegate.CreateDelegate(typeof(Action), end));
            if (universalPass != null)
            {
                var read = system.GetMethod("GetRenderViewportScale", Static, null, Type.EmptyTypes, null);
                if (read == null || read.ReturnType != typeof(float) || read.ContainsGenericParameters)
                    throw new InvalidOperationException("urp_xr_display_unavailable");
                result.ViewportScale = (Func<float>)Delegate.CreateDelegate(typeof(Func<float>), read);
                if (!ViewportAvailable(result.ViewportScale))
                    throw new InvalidOperationException("urp_xr_display_unavailable");
            }
            return result;
        }

#if UGEVR_LEGACY_UNITY
        static Type BuilderType() => throw new NotSupportedException("Monolithic Unity has no SRP XR layout.");
#else
        static Type BuilderType() => typeof(Builder<,,,,>);

        sealed class Builder<TLayout, TPass, TInfo, TView, TCull> : XrLayoutBindings
            where TLayout : class where TPass : class where TInfo : struct where TView : struct where TCull : struct
        {
            delegate bool ReadCull(Camera camera, out TCull value);
            delegate void Set<T, TValue>(ref T value, TValue field);
            delegate TView MakeView(Matrix4x4 proj, Matrix4x4 view, Rect rect, Mesh mesh, int slice);
            readonly ReadCull read;
            readonly Set<TCull, Matrix4x4> stereoView, stereoProjection;
            readonly Set<TCull, float> separation, distance;
            readonly Set<TCull, int> options;
            delegate int GetOptions(ref TCull value);
            readonly GetOptions getOptions;
            readonly Func<TInfo, TPass> create;
            readonly Set<TInfo, TCull> parameters;
            readonly Set<TInfo, RenderTargetIdentifier> target;
            readonly Set<TInfo, RenderTextureDescriptor> descriptor;
            readonly Set<TInfo, int> multipass, culling, width, height;
            readonly Set<TInfo, bool> lastPass;
            readonly Set<TInfo, float> scale;
            readonly Set<TInfo, Material> material;
            readonly Func<Material> getMaterial;
            readonly MakeView makeView;
            readonly Action<TPass, TView> addView;
            readonly Action<TLayout, Camera, TPass> addPass;
            readonly Action<TPass> release;
            readonly Func<TPass, bool> enabled;
            readonly Func<TPass, int> count;
            TCull shared;

            static T DelegateFor<T>(MethodInfo method) where T : Delegate =>
                (T)Delegate.CreateDelegate(typeof(T), method);

            static Set<TInfo, T> Field<T>(string name, bool optional = false)
            {
                var field = typeof(TInfo).GetField(name, Instance);
                if (field == null && optional) return null;
                if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                    throw new MissingFieldException(typeof(TInfo).FullName, name);
                var setter = SrpReflection.NewMethod(typeof(Set<TInfo, T>), name);
                var il = setter.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, field);
                il.Emit(OpCodes.Ret);
                return (Set<TInfo, T>)setter.CreateDelegate(typeof(Set<TInfo, T>));
            }

            static MakeView BindView()
            {
                var matrix = typeof(Matrix4x4);
                var mesh = typeof(Mesh);
                var rect = typeof(Rect);
                var slice = typeof(int);
                var args = new[] { matrix, matrix, rect, mesh, slice };
                var ctor = typeof(TView).GetConstructor(Instance | BindingFlags.ExactBinding, null,
                    new[] { matrix, matrix, matrix, typeof(bool), rect, mesh, mesh, slice }, null)
                    ?? typeof(TView).GetConstructor(Instance | BindingFlags.ExactBinding, null,
                        new[] { matrix, matrix, matrix, typeof(bool), rect, mesh, slice }, null)
                    ?? typeof(TView).GetConstructor(Instance | BindingFlags.ExactBinding, null, args, null)
                    ?? throw new MissingMethodException(typeof(TView).FullName, ".ctor");
                var method = SrpReflection.NewMethod(typeof(MakeView), "CreateXRView");
                var il = method.GetILGenerator();
                int n = ctor.GetParameters().Length;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                if (n > 5)
                {
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldc_I4_0);
                }
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                if (n == 8) il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldarg_S, (byte)4);
                il.Emit(OpCodes.Newobj, ctor);
                il.Emit(OpCodes.Ret);
                return (MakeView)method.CreateDelegate(typeof(MakeView));
            }

            public Builder(Type system, MethodInfo factory)
            {
                var cameraCull = Require(typeof(Camera), "TryGetCullingParameters", Instance, typeof(bool), typeof(TCull).MakeByRefType());
                if (!cameraCull.GetParameters()[0].IsOut) throw new InvalidOperationException("xr_cull_signature");
                read = DelegateFor<ReadCull>(cameraCull);
                stereoView = DelegateFor<Set<TCull, Matrix4x4>>(Require(typeof(TCull), "set_stereoViewMatrix", Instance, typeof(void), typeof(Matrix4x4)));
                stereoProjection = DelegateFor<Set<TCull, Matrix4x4>>(Require(typeof(TCull), "set_stereoProjectionMatrix", Instance, typeof(void), typeof(Matrix4x4)));
                separation = DelegateFor<Set<TCull, float>>(Require(typeof(TCull), "set_stereoSeparationDistance", Instance, typeof(void), typeof(float)));
                distance = DelegateFor<Set<TCull, float>>(Require(typeof(TCull), "set_shadowDistance", Instance, typeof(void), typeof(float)));
                var flags = typeof(TCull).GetProperty("cullingOptions", Instance);
                if (flags == null || !flags.PropertyType.IsEnum || Enum.GetUnderlyingType(flags.PropertyType) != typeof(int))
                    throw new InvalidOperationException("xr_culling_options");
                // Mono need not accept an int delegate for an enum accessor.
                getOptions = SrpReflection.TryCompile<GetOptions>("GetCullOptions", il =>
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, flags.GetGetMethod(true));
                });
                options = SrpReflection.TryCompile<Set<TCull, int>>("SetCullOptions", il =>
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, flags.GetSetMethod(true));
                });
                if (getOptions == null || options == null) throw new InvalidOperationException("xr_culling_options");

                create = DelegateFor<Func<TInfo, TPass>>(factory);
                parameters = Field<TCull>("cullingParameters");
                target = Field<RenderTargetIdentifier>("renderTarget");
                descriptor = Field<RenderTextureDescriptor>("renderTargetDesc");
                multipass = Field<int>("multipassId");
                culling = Field<int>("cullingPassId");
                width = Field<int>("renderTargetScaledWidth", true);
                height = Field<int>("renderTargetScaledHeight", true);
                if ((width == null) != (height == null)) throw new InvalidOperationException("xr_scaled_dimensions");
                lastPass = Field<bool>("isLastCameraPass", true);
                scale = Field<float>("occlusionMeshScale", true);
                material = Field<Material>("occlusionMeshMaterial", true);
                var occlusion = system.GetField("s_OcclusionMeshMaterial", Static);
                if (material != null && occlusion != null && occlusion.FieldType == typeof(Material))
                {
                    var getter = SrpReflection.NewMethod(typeof(Func<Material>), "GetOcclusion");
                    var il = getter.GetILGenerator();
                    il.Emit(OpCodes.Ldsfld, occlusion);
                    il.Emit(OpCodes.Ret);
                    getMaterial = (Func<Material>)getter.CreateDelegate(typeof(Func<Material>));
                }
                makeView = BindView();
                addView = DelegateFor<Action<TPass, TView>>(Require(typeof(TPass), "AddView", Instance, typeof(void), typeof(TView)));
                addPass = DelegateFor<Action<TLayout, Camera, TPass>>(Require(typeof(TLayout), "AddPass", Instance, typeof(void), typeof(Camera), typeof(TPass)));
                release = DelegateFor<Action<TPass>>(Require(typeof(TPass), "Release", Instance, typeof(void)));
                enabled = DelegateFor<Func<TPass, bool>>(Require(typeof(TPass), "get_enabled", Instance, typeof(bool)));
                count = DelegateFor<Func<TPass, int>>(Require(typeof(TPass), "get_viewCount", Instance, typeof(int)));
            }

            internal override void Cull(Camera camera, Matrix4x4 view, Matrix4x4 projection, float ipd, bool stripShadows, bool stripProbes)
            {
                if (!read(camera, out shared)) throw new InvalidOperationException("xr_cull_unavailable");
                stereoView(ref shared, view);
                stereoProjection(ref shared, projection);
                separation(ref shared, ipd);
                if (stripShadows) distance(ref shared, 0);
                // Camera settings alone cannot prove that the native copy
                // actually disabled single-viewpoint occlusion.
                const int occlusionCull = 2, shadowCasters = 64, reflectionProbes = 8;
                int strip = occlusionCull | (stripShadows ? shadowCasters : 0) | (stripProbes ? reflectionProbes : 0);
                options(ref shared, getOptions(ref shared) & ~strip);
                if ((getOptions(ref shared) & strip) != 0) throw new InvalidOperationException("xr_cull_options");
            }

            internal override object Create(RenderTexture texture, RenderTargetIdentifier id, int eye, bool last)
            {
                TInfo info = default;
                target(ref info, id);
                descriptor(ref info, texture.descriptor);
                parameters(ref info, shared);
                multipass(ref info, eye);
                culling(ref info, 0);
                width?.Invoke(ref info, texture.width);
                height?.Invoke(ref info, texture.height);
                lastPass?.Invoke(ref info, last);
                scale?.Invoke(ref info, 1f);
                if (getMaterial != null) material(ref info, getMaterial());
                return create(info);
            }

            internal override void AddView(object pass, Matrix4x4 projection, Matrix4x4 view, Rect viewport, Mesh mesh, int slice) =>
                addView((TPass)pass, makeView(projection, view, viewport, mesh, slice));
            internal override void Register(object layout, Camera camera, object pass) => addPass((TLayout)layout, camera, (TPass)pass);
            internal override void Release(object pass) => release((TPass)pass);
            internal override void Validate(object pass, int views)
            {
                if (!enabled((TPass)pass) || count((TPass)pass) != views)
                    throw new InvalidOperationException("xr_pass_disabled_or_incomplete");
            }
        }
#endif
    }
}
