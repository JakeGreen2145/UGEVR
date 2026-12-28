using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // Both pipelines authorize the same camera pair and release the same
    // context-bound handle. The adapters only install their native call sites.
    internal abstract class SrpCullBridge : ISrpRightEyeCullConsumer, IDisposable
    {
        protected SrpCullHook hook;
        internal SrpCullContext Context => hook.Context;
        public abstract bool IsValid { get; }
        internal bool IsInRenderContext => IsValid && Context.InRender;
        internal bool IsRightEyeBound => IsValid && Context.RightEyeBound;
        internal long CullCallsSkipped => Context.CullCallsSkipped;
        internal long CrossContextRefusals => Context.CrossContextRefusals;

        object handle;
        ulong token;
        internal bool HasBoundRightEye => IsValid && Context.RightEyeBound;

        internal bool CaptureLeftEyeCullResults(ulong next)
        {
            ReleaseCapturedCullResults();
            if (!IsValid || !hook.Capture(next, ref handle)) return false;
            token = next;
            return true;
        }

        public bool ConsumeCullToken(ulong requested)
        {
            if (requested == 0 || requested != token || !IsValid) return false;
            token = 0;
            return hook.Bind(requested, handle);
        }

        internal void ReleaseCapturedCullResults()
        {
            if (hook != null) Context.Restore();
            token = 0;
        }

        protected void ReleaseHook()
        {
            ReleaseCapturedCullResults();
            Context.Release(ref handle);
            hook.Dispose();
        }

        public abstract void Dispose();
    }

    // Stored on the render context, never on a static generic interceptor.
    internal sealed class SrpCullLimits
    {
        internal readonly CullingPlane[] Union = new CullingPlane[6], Eye = new CullingPlane[6];
        internal readonly float[] Distances = new float[32];
        internal int Flags, Lights, Pixels;
        internal float Shadows, FieldOfView;
        internal Vector3 Origin;

        // Unity orders left/right, bottom/top and near/far. Intersect one
        // plane from each pair to recover each corner without a matrix inverse.
        internal bool CoversEye()
        {
            for (int i = 0; i < 8; ++i)
            {
                var a = Eye[i & 1];
                var b = Eye[2 + ((i >> 1) & 1)];
                var c = Eye[4 + (i >> 2)];
                Position bc = Cross(b, c);
                double det = a.Nx * bc.X + a.Ny * bc.Y + a.Nz * bc.Z;
                if (!(Math.Abs(det) > 1e-10)) return false;
                var point = (bc * a.Distance + Cross(c, a) * b.Distance + Cross(a, b) * c.Distance) * (-1 / det);
                for (int j = 0; j < 6; ++j)
                    if (!(Eye[j].SignedDistance(point) >= -1e-4 && Union[j].SignedDistance(point) >= -1e-4))
                        return false;
            }
            return true;
        }

        static Position Cross(CullingPlane a, CullingPlane b) => new Position(
            a.Ny * b.Nz - a.Nz * b.Ny, a.Nz * b.Nx - a.Nx * b.Nz, a.Nx * b.Ny - a.Ny * b.Nx);

        internal static bool MatchesPlane(Matrix4x4 m, int index, CullingPlane plane)
        {
            int row = index / 2;
            double sign = (index & 1) == 0 ? 1 : -1;
            double x = m[3, 0] + sign * m[row, 0], y = m[3, 1] + sign * m[row, 1];
            double z = m[3, 2] + sign * m[row, 2], d = m[3, 3] + sign * m[row, 3];
            double length = Math.Sqrt(x*x + y*y + z*z);
            return length > 1e-12 && Math.Abs(x / length - plane.Nx) <= 1e-5 &&
                Math.Abs(y / length - plane.Ny) <= 1e-5 && Math.Abs(z / length - plane.Nz) <= 1e-5 &&
                Math.Abs(d / length - plane.Distance) <= 1e-4;
        }
    }

    // Bind accessors once. Plane and LODParameters are Unity value types and
    // are read directly into IL locals, without boxing or detouring accessors.
    internal static class SrpNativeParameters<TParams> where TParams : struct
    {
        delegate T Read<T>(ref TParams parameters);
        delegate T ReadIndex<T>(ref TParams parameters, int index);
        delegate void WriteOptions(ref TParams parameters, int options);
        const int OcclusionCull = 1 << 1, Stereo = 1 << 4;
        static readonly Read<int> options = Getter<int>("cullingOptions");
        static readonly Read<Matrix4x4> matrix = Getter<Matrix4x4>("cullingMatrix");
        static readonly Read<uint> mask = Getter<uint>("cullingMask");
        static readonly Read<int> planes = Getter<int>("cullingPlaneCount");
        static readonly Read<bool> orthographic = Getter<bool>("isOrthographic");
        static readonly Read<int> lights = Getter<int>("maximumVisibleLights");
        static readonly Read<float> shadows = Getter<float>("shadowDistance");
        static readonly Read<Vector3> origin = Getter<Vector3>("origin");
        static readonly Read<int> pixels = Lod<int>("cameraPixelHeight");
        static readonly Read<float> fieldOfView = Lod<float>("fieldOfView");
        static readonly Read<Vector3> lodPosition = Lod<Vector3>("cameraPosition");
        static readonly Read<bool> lodOrtho = Lod<bool>("isOrthographic");
        static readonly ReadIndex<float> distance = SrpReflection.TryCompile<ReadIndex<float>>("Ugevr_LayerDistance", il =>
        {
            var method = typeof(TParams).GetMethod("GetLayerCullingDistance", new[] { typeof(int) });
            if (method.IsStatic || method.ReturnType != typeof(float)) throw new InvalidOperationException();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, method);
        });
        static readonly ReadIndex<CullingPlane> plane = SrpReflection.TryCompile<ReadIndex<CullingPlane>>("Ugevr_ReadPlane", il =>
        {
            var method = typeof(TParams).GetMethod("GetCullingPlane", new[] { typeof(int) });
            var type = method.ReturnType;
            if (method.IsStatic || !type.IsValueType) throw new InvalidOperationException();
            var value = il.DeclareLocal(type);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Stloc, value);
            Load<Vector3>(il, value, "normal");
            Load<float>(il, value, "distance");
            il.Emit(OpCodes.Call, typeof(SrpNativeParameters<TParams>).GetMethod(nameof(ToPlane)));
        });

        public static CullingPlane ToPlane(Vector3 normal, float d) => new CullingPlane(normal.x, normal.y, normal.z, d);

        static void Load<T>(ILGenerator il, LocalBuilder local, string name)
        {
            var getter = local.LocalType.GetProperty(name).GetGetMethod();
            if (getter.IsStatic || getter.ReturnType != typeof(T)) throw new InvalidOperationException();
            il.Emit(OpCodes.Ldloca, local);
            il.Emit(OpCodes.Call, getter);
        }

        static Read<T> Lod<T>(string name) => SrpReflection.TryCompile<Read<T>>("Ugevr_Lod_" + name, il =>
        {
            var method = typeof(TParams).GetProperty("lodParameters").GetGetMethod();
            if (method.IsStatic || !method.ReturnType.IsValueType) throw new InvalidOperationException();
            var value = il.DeclareLocal(method.ReturnType);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, method);
            il.Emit(OpCodes.Stloc, value);
            Load<T>(il, value, name);
        });

        static readonly WriteOptions write = SrpReflection.TryCompile<WriteOptions>("Ugevr_WriteCullOptions", il =>
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(TParams).GetProperty("cullingOptions").GetSetMethod());
        });

        internal static bool Ready => options != null && write != null && matrix != null && mask != null &&
            planes != null && orthographic != null && plane != null && lights != null && shadows != null &&
            origin != null && distance != null && pixels != null && fieldOfView != null && lodPosition != null && lodOrtho != null;

        static Read<T> Getter<T>(string name)
        {
            var property = typeof(TParams).GetProperty(name);
            if (property?.GetGetMethod() == null || property.GetGetMethod().IsStatic) return null;
            var type = property.PropertyType;
            if (name == "cullingOptions")
            {
                if (!type.IsEnum || Enum.GetUnderlyingType(type) != typeof(int) ||
                    !Equals(type.GetField("OcclusionCull")?.GetRawConstantValue(), OcclusionCull) ||
                    !Equals(type.GetField("Stereo")?.GetRawConstantValue(), Stereo)) return null;
            }
            else if (type != typeof(T)) return null;
            return SrpReflection.TryCompile<Read<T>>("Ugevr_Read_" + name, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, property.GetGetMethod());
            });
        }

        internal static string Check(SrpCullContext owner, ref TParams p, bool publish, out bool requested)
        {
            requested = false;
            if (!Ready) return "native_parameters_unavailable";
            try
            {
                var limits = owner.Limits;
                int flags = options(ref p);
                requested = (flags & OcclusionCull) != 0;
                if ((flags & Stereo) != 0 || (requested && !owner.AllowOcclusionRemoval) ||
                    (!publish && (flags & ~OcclusionCull) != limits.Flags)) return "native_culling_options";
                if (orthographic(ref p) || lodOrtho(ref p)) return "native_orthographic";
                var m = matrix(ref p);
                if (!owner.MatchesUnion(m, mask(ref p), publish)) return "native_matrix_or_mask";
                int max = lights(ref p), height = pixels(ref p);
                float shadow = shadows(ref p), fov = fieldOfView(ref p);
                var pos = origin(ref p);
                // Unity's ScriptableCullingParameters.maximumVisibleLights defaults to -1 (unlimited).
                if (max < -1 || (!publish && limits.Lights >= 0 && (max < 0 || max > limits.Lights)))
                    return "native_light_limit";
                if (!(shadow >= 0 && shadow < float.PositiveInfinity) || (!publish && shadow > limits.Shadows))
                    return "native_shadow_distance";
                if (!(Math.Abs(pos.x) < float.PositiveInfinity && Math.Abs(pos.y) < float.PositiveInfinity &&
                      Math.Abs(pos.z) < float.PositiveInfinity) || !UnityValue.Same(pos, lodPosition(ref p)) ||
                    (!publish && !owner.CompatibleOrigin(limits.Origin, pos))) return "native_cull_origin";
                if (height <= 0 || !(fov > 0 && fov < 180) ||
                    (!publish && (height != limits.Pixels || fov != limits.FieldOfView))) return "native_lod";
                // Unity populates default GetLayerCullingDistance(i) with camera.farClipPlane (> 0).
                // With planar layer culling (layerCullSpherical == false), a layer distance equal to
                // farClipPlane matches the frustum far plane already verified by CoversEye().
                // Spherical layer culling depends on radial distance from the eye origin and must
                // never be treated as covered by planar frustum planes across offset stereo eyes.
                bool planarFarOk = owner.PlanarDefaultFarClipAllowed;
                float farClip = owner.UnionFarClip;
                for (int i = 0; i < limits.Distances.Length; ++i)
                {
                    float d = distance(ref p, i);
                    if (!(d >= 0 && d < float.PositiveInfinity)) return "native_layer_distance";
                    if (publish) limits.Distances[i] = d;
                    else if (d != limits.Distances[i] ||
                        (d > 0 && !(planarFarOk && d >= farClip - 1e-3f) && !UnityValue.Same(pos, limits.Origin)))
                        return "native_layer_distance";
                }
                if (planes(ref p) != 6) return "native_plane_count";
                var target = publish ? limits.Union : limits.Eye;
                for (int i = 0; i < target.Length; ++i)
                {
                    target[i] = plane(ref p, i);
                    if (!SrpCullLimits.MatchesPlane(m, i, target[i])) return "native_culling_plane";
                }
                if (!publish) return limits.CoversEye() ? null : "native_eye_outside_union";
                limits.Flags = flags & ~OcclusionCull;
                limits.Lights = max;
                limits.Shadows = shadow;
                limits.Pixels = height;
                limits.FieldOfView = fov;
                limits.Origin = pos;
                if (requested)
                {
                    write(ref p, limits.Flags);
                    if (options(ref p) != limits.Flags) return "native_occlusion_write";
                }
                return null;
            }
            catch { return "native_parameters_unavailable"; }
        }
    }

    // Inspect the final Cull arguments, after renderer features and HDRP callbacks.
    // Unity's XR subsystem supplies its own culling pass. A manual camera pair
    // cannot infer binocular visibility from Stereo, the apex or an IPD alone.
    internal static class SrpNativeCull<TContext, TParams, TResult>
        where TContext : struct where TParams : struct where TResult : struct
    {
        delegate TResult CullDelegate(ref TContext context, ref TParams parameters);
        static readonly MethodInfo native = typeof(TContext).GetMethod("Cull", new[] { typeof(TParams).MakeByRefType() });
        static readonly CullDelegate cull = SrpReflection.TryCompile<CullDelegate>("Ugevr_NativeCull", il =>
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, native);
        });
        public static SrpCullContext HdrpContext = null;
        public static MethodInfo BeginCameraTarget = null;
        public static Action<TContext, Camera> BeginCameraAction = null;
        public static bool BeginCameraRewritten = false;
        [ThreadStatic] static Camera suppressBeginCamera;
        public static bool Ready => cull != null && SrpNativeParameters<TParams>.Ready;

        public static void SetSuppressBeginCamera(Camera camera) => suppressBeginCamera = camera;

        public static void InvokeBeginCamera(TContext context, Camera camera)
        {
            if (ReferenceEquals(suppressBeginCamera, camera))
            {
                suppressBeginCamera = null;
                return;
            }
            BeginCameraAction?.Invoke(context, camera);
        }

        public static TResult Urp(ref TContext context, ref TParams parameters) =>
            Invoke(UrpCullCallInterceptor<TContext, TParams, TResult>.ActiveContext, null, ref context, ref parameters);

        public static TResult Hdrp(ref TContext context, ref TParams parameters, Camera camera) =>
            Invoke(HdrpContext, camera, ref context, ref parameters);

        static TResult Invoke(SrpCullContext owner, Camera camera, ref TContext context, ref TParams parameters)
        {
            if (owner == null || !owner.TryBeginUnionCull(camera))
                return cull(ref context, ref parameters);

            // Keep the caller's parameters intact even if native Cull throws.
            TParams local = parameters;
            string refusal = SrpNativeParameters<TParams>.Check(owner, ref local, true, out bool requested);
            if (refusal != null)
            {
                owner.RefuseNative(refusal);
                return cull(ref context, ref parameters);
            }
            TResult result = cull(ref context, ref local);
            owner.NoteCullOptions(requested);
            return result;
        }

        // HDRP TryCull receives its parameters by value and can change them before
        // calling Cull. Rewrite only a unique scene call in that static method.
        // When TryCull invokes BeginCameraRendering before Cull (HDRP 14), rewrite
        // that unique call too so reuse validation can run after the callback without
        // firing BeginCameraRendering twice on fallback.
        public static IEnumerable<CodeInstruction> RewriteHdrp(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            BeginCameraRewritten = false;
            int index = -1;
            int beginIndex = -1;
            var beginTarget = BeginCameraTarget;
            for (int i = 0; i < code.Count; ++i)
            {
                if (code[i].opcode == OpCodes.Call && Equals(code[i].operand, native))
                {
                    if (index >= 0 || code[i].blocks.Count != 0) return code;
                    index = i;
                }
                else if (beginTarget != null &&
                         (code[i].opcode == OpCodes.Call || code[i].opcode == OpCodes.Callvirt) &&
                         Equals(code[i].operand, beginTarget))
                {
                    if (beginIndex >= 0 || code[i].blocks.Count != 0) return code;
                    beginIndex = i;
                }
            }
            if (index >= 0)
            {
                if (beginTarget != null)
                {
                    if (beginIndex < 0 || beginIndex >= index) return code;
                    code[beginIndex] = new CodeInstruction(code[beginIndex])
                    {
                        opcode = OpCodes.Call,
                        operand = typeof(SrpNativeCull<TContext, TParams, TResult>).GetMethod(nameof(InvokeBeginCamera))
                    };
                    BeginCameraRewritten = true;
                }
                code[index] = new CodeInstruction(code[index]) { opcode = OpCodes.Ldarg_0, operand = null };
                code.Insert(index + 1, new CodeInstruction(OpCodes.Call,
                    typeof(SrpNativeCull<TContext, TParams, TResult>).GetMethod(nameof(Hdrp))));
            }
            return code;
        }
    }

    // Harmony may rebuild the method when another mod patches it. Keep the
    // call mapping alive for exactly as long as our pipeline hook is installed.
    internal sealed class SrpCullHook : IDisposable
    {
        readonly MethodInfo target, replacement;
        readonly FieldInfo activeContext;
        readonly Type guard;
        readonly FieldInfo hdrpContext;
        readonly MethodInfo beginCameraTarget;
        readonly Delegate beginCameraAction;
        internal readonly Action<Camera> SuppressBeginCamera;
        internal readonly SrpCullContext Context;
        readonly SrpHookSet patches;
        readonly object pipeline;
        bool matched;
        internal bool Valid { get; private set; }

        internal static MethodInfo FindRenderMethod(Type pipelineType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = pipelineType.GetMethods(flags);
            MethodInfo arrayOverload = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "Render" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != contextType) continue;
                if (ps[1].ParameterType.IsGenericType &&
                    ps[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>) &&
                    ps[1].ParameterType.GetGenericArguments()[0] == typeof(Camera))
                    return m;
                if (ps[1].ParameterType == typeof(Camera[]))
                    arrayOverload = m;
            }
            return arrayOverload;
        }

        internal SrpCullHook(object pipeline, SrpHookSet patches,
            Type interceptor, MethodInfo target, Delegate original,
            MethodInfo beginCameraTarget = null, Delegate beginCameraAction = null)
        {
            this.pipeline = pipeline;
            this.patches = patches;
            this.target = target;
            this.beginCameraTarget = beginCameraTarget;
            this.beginCameraAction = beginCameraAction;
            replacement = interceptor.GetMethod("Intercept");
            activeContext = interceptor.GetField("ActiveContext");
            Context = (SrpCullContext)Activator.CreateInstance(activeContext.FieldType);
            bool hdrp = target.IsStatic;
            var args = target.GetParameters();
            var context = hdrp ? args[2].ParameterType : target.DeclaringType;
            var parameters = hdrp ? args[4].ParameterType : args[0].ParameterType.GetElementType();
            var native = context.GetMethod("Cull", new[] { parameters.MakeByRefType() });
            guard = typeof(SrpNativeCull<,,>).MakeGenericType(context, parameters, native.ReturnType);
            if ((bool)guard.GetProperty("Ready").GetValue(null, null))
            {
                if (hdrp)
                {
                    hdrpContext = guard.GetField("HdrpContext");
                    SuppressBeginCamera = (Action<Camera>)Delegate.CreateDelegate(
                        typeof(Action<Camera>), guard.GetMethod("SetSuppressBeginCamera"));
                }
                else original = Delegate.CreateDelegate(original.GetType(), guard.GetMethod("Urp"));
                Context.HasParameterGuard = true;
            }
            interceptor.GetField("Original").SetValue(null, original);
            activeContext.SetValue(null, Context);
        }

        // HDRP calls TryCull directly in Render. URP calls Cull inside RenderSingleCamera.
        // In either case, only the outer Render owns the lifetime of the native results.
        internal void Install(Type bridge, MethodInfo render, MethodInfo inner = null,
            MethodInfo innerPrefix = null, MethodInfo innerFinalizer = null)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var prefix = bridge.GetMethod("BeforeRender", flags);
            var finalizer = bridge.GetMethod("AfterRender", flags);
            var rewrite = bridge.GetMethod("TranspileCull", flags);
            if (prefix == null || finalizer == null || rewrite == null ||
                !render.DeclaringType.IsClass || render.ReturnType != typeof(void) ||
                (inner != null && (!inner.DeclaringType.IsClass ||
                    (inner.ReturnType != typeof(void) && inner.ReturnType != typeof(bool))))) return;
            if (hdrpContext != null)
            {
                if (!target.IsStatic || !target.DeclaringType.IsClass || target.ReturnType != typeof(bool)) return;
                hdrpContext.SetValue(null, Context);
                guard.GetField("BeginCameraTarget").SetValue(null, beginCameraTarget);
                guard.GetField("BeginCameraAction").SetValue(null, beginCameraAction);
                guard.GetField("BeginCameraRewritten").SetValue(null, false);
                patches.Patch(target, transpiler: guard.GetMethod("RewriteHdrp"));
                if (beginCameraTarget != null && !(bool)guard.GetField("BeginCameraRewritten").GetValue(null))
                    return;
            }
            else if (beginCameraTarget != null)
            {
                // Cannot validate Eye 1 after TryCull's BeginCameraRendering without a native guard.
                return;
            }
            patches.Patch(render, prefix, finalizer: finalizer, transpiler: inner == null ? rewrite : null);
            if (inner != null) patches.Patch(inner, prefix: innerPrefix, transpiler: rewrite, finalizer: innerFinalizer);
            Valid = matched;
        }

        internal void BeginRender()
        {
            if (Valid) Context.BeginRender();
        }

        internal bool Capture(ulong token, ref object handle) =>
            UnityPipelineAccess.IsCurrent(pipeline) && Context.Capture(token, ref handle);

        internal bool Bind(ulong token, object handle) =>
            UnityPipelineAccess.IsCurrent(pipeline) && Context.Bind(token, handle);

        internal IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            matched = false;
            var output = new List<CodeInstruction>();
            foreach (var instr in instructions)
            {
                if ((instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt) &&
                    Equals(instr.operand, target))
                {
                    matched = true;
                    output.Add(new CodeInstruction(instr) { opcode = OpCodes.Call, operand = replacement });
                }
                else output.Add(instr);
            }
            return output;
        }

        public void Dispose()
        {
            Valid = false;
            Context.Close();
            try
            {
                // A detour already on the stack can still call the original.
                if (hdrpContext != null && ReferenceEquals(hdrpContext.GetValue(null), Context))
                {
                    hdrpContext.SetValue(null, null);
                    guard.GetField("BeginCameraTarget").SetValue(null, null);
                    guard.GetField("BeginCameraAction").SetValue(null, null);
                    guard.GetField("BeginCameraRewritten").SetValue(null, false);
                }
                if (ReferenceEquals(activeContext.GetValue(null), Context))
                    activeContext.SetValue(null, null);
            }
            catch { }
            patches.Dispose();
        }
    }
}
