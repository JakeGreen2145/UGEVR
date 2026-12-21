using System;
using System.Reflection;
using System.Reflection.Emit;

namespace Ugevr
{
    // Explicit handoff contract for actual shadow-map capture on Left eye and
    // texture/matrix rebinding on Right eye. UnityShadowCascadeSink refuses to
    // suppress shadow rendering or claim shadow reuse unless a real handoff is bound.
    public interface ISrpShadowMapHandoff
    {
        bool HasCapturedShadowMaps { get; }
        bool CaptureLeftEyeShadows(int cascadeCount);
        bool BindCapturedShadowsForRightEye();
        void ReleaseCapturedShadows();
    }

    // Transactional, fail-closed ISrpShadowCascadeSink targeting URP's
    // UniversalAdditionalCameraData.renderShadows (or equivalent shadow-rendering bool)
    // via cached zero-alloc delegates. Restores exact prior state on partial failure,
    // downstream Post-FX failure, or EyeScope.Dispose(), and relinquishes ownership
    // if the game mutates renderShadows mid-eye.
    public sealed class UnityShadowCascadeSink : ISrpShadowCascadeSink
    {
        static readonly object BoxedTrue = true;
        static readonly object BoxedFalse = false;
        static readonly MethodInfo BindBoolSetterMethod =
            typeof(UnityShadowCascadeSink).GetMethod("BindBoolSetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);

        readonly Func<object, bool> getRenderShadows;
        readonly Action<object, bool> setRenderShadows;
        readonly StereoShadowCascade[] activeCascades = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];

        object targetCameraData;
        ISrpShadowMapHandoff handoff;
        bool hasSnapshot;
        bool savedRenderShadows;
        bool suppressedInScope;
        bool gameMutated;
        int cascadeCount;
        int savedCascadeCount;

        public bool IsBindingValid => getRenderShadows != null && setRenderShadows != null;
        public bool IsWiredForReuse => IsBindingValid && targetCameraData != null && handoff != null && !gameMutated;
        public bool HasActiveSnapshot => hasSnapshot;
        public bool GameMutated => gameMutated;
        public int ActiveCascadeCount => cascadeCount;
        public ISrpShadowMapHandoff Handoff => handoff;

        public StereoShadowCascade GetActiveCascade(int index)
        {
            if (index < 0 || index >= cascadeCount)
                throw new ArgumentOutOfRangeException("index");
            return activeCascades[index];
        }

        public static UnityShadowCascadeSink CreateForUrp()
        {
            var type = Type.GetType(
                "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime",
                false);
            return new UnityShadowCascadeSink(type, "renderShadows");
        }

        public UnityShadowCascadeSink(Type cameraDataType, string renderShadowsMemberName = "renderShadows")
        {
            if (cameraDataType == null || string.IsNullOrEmpty(renderShadowsMemberName))
                return;

            var prop = cameraDataType.GetProperty(renderShadowsMemberName, BindingFlags.Instance | BindingFlags.Public);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.CanRead && prop.CanWrite)
            {
                getRenderShadows = SrpReflection.BindGetter<bool>(prop.DeclaringType, prop);
                var setMethod = prop.GetSetMethod(false);
                if (setMethod != null && !setMethod.IsStatic)
                    setRenderShadows = BindBoolSetter(prop.DeclaringType, setMethod);
                return;
            }

            var field = cameraDataType.GetField(renderShadowsMemberName, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(bool))
            {
                getRenderShadows = CompileBoolFieldGetter(field);
                setRenderShadows = CompileBoolFieldSetter(field);
            }
        }

        public void Bind(object cameraData, ISrpShadowMapHandoff shadowHandoff)
        {
            if (hasSnapshot)
                throw new InvalidOperationException("Cannot rebind UnityShadowCascadeSink while a snapshot is active.");
            targetCameraData = cameraData;
            handoff = shadowHandoff;
            gameMutated = false;
        }

        public void BeginUpdate()
        {
            if (hasSnapshot)
                throw new InvalidOperationException("Nested UnityShadowCascadeSink.BeginUpdate() is not supported.");

            savedCascadeCount = cascadeCount;
            suppressedInScope = false;
            if (IsBindingValid && targetCameraData != null)
                savedRenderShadows = getRenderShadows(targetCameraData);
            hasSnapshot = true;
        }

        public void SetCascadeCount(int count)
        {
            if (!hasSnapshot)
                throw new InvalidOperationException("UnityShadowCascadeSink.BeginUpdate() must precede SetCascadeCount().");
            if (count < 0 || count > StereoShadowCascadePlanner.MaxCascades)
                throw new ArgumentOutOfRangeException("count");
            cascadeCount = count;
        }

        public void SetCascade(int cascadeIndex, StereoShadowCascade cascade)
        {
            if (!hasSnapshot)
                throw new InvalidOperationException("UnityShadowCascadeSink.BeginUpdate() must precede SetCascade().");
            if (cascadeIndex < 0 || cascadeIndex >= cascadeCount)
                throw new ArgumentOutOfRangeException("cascadeIndex");
            activeCascades[cascadeIndex] = cascade;
        }

        public bool CommitLeftEyeCapture()
        {
            if (!IsWiredForReuse || !hasSnapshot || cascadeCount <= 0)
                return false;
            return handoff.CaptureLeftEyeShadows(cascadeCount);
        }

        // Suppresses redundant Right-eye shadow-map rendering ONLY after the handoff target
        // confirms captured Left-eye shadow maps are bound for Right-eye sampling.
        public bool TrySuppressRightEyeShadowPass()
        {
            if (!IsWiredForReuse || !handoff.HasCapturedShadowMaps)
                return false;
            if (!handoff.BindCapturedShadowsForRightEye())
                return false;

            if (!hasSnapshot)
                BeginUpdate();

            if (savedRenderShadows)
            {
                suppressedInScope = true;
                setRenderShadows(targetCameraData, false);
            }
            return true;
        }

        public void ReleaseCapturedShadows()
        {
            if (handoff != null && handoff.HasCapturedShadowMaps)
                handoff.ReleaseCapturedShadows();
        }

        public void Restore()
        {
            if (!hasSnapshot) return;
            try
            {
                cascadeCount = savedCascadeCount;
                if (suppressedInScope && IsBindingValid && targetCameraData != null)
                {
                    suppressedInScope = false;
                    // Relinquish ownership if the game externally re-enabled renderShadows mid-eye.
                    if (getRenderShadows(targetCameraData))
                    {
                        gameMutated = true;
                    }
                    else
                    {
                        setRenderShadows(targetCameraData, savedRenderShadows);
                    }
                }
            }
            finally
            {
                suppressedInScope = false;
                hasSnapshot = false;
            }
        }

        static Action<object, bool> BindBoolSetter(Type declaringType, MethodInfo setMethod)
        {
            var binder = BindBoolSetterMethod.MakeGenericMethod(declaringType);
            return (Action<object, bool>)binder.Invoke(null, new object[] { setMethod });
        }

        static Action<object, bool> BindBoolSetterGeneric<TInstance>(MethodInfo setMethod)
        {
            var typed = (Action<TInstance, bool>)Delegate.CreateDelegate(typeof(Action<TInstance, bool>), setMethod);
            return (target, value) => typed((TInstance)target, value);
        }

        static Func<object, bool> CompileBoolFieldGetter(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "GetShadowBool_" + field.DeclaringType.Name + "_" + field.Name,
                    typeof(bool),
                    new[] { typeof(object) },
                    field.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
            }
            catch
            {
                return target => (bool)field.GetValue(target);
            }
        }

        static Action<object, bool> CompileBoolFieldSetter(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "SetShadowBool_" + field.DeclaringType.Name + "_" + field.Name,
                    typeof(void),
                    new[] { typeof(object), typeof(bool) },
                    field.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, field);
                il.Emit(OpCodes.Ret);
                return (Action<object, bool>)dm.CreateDelegate(typeof(Action<object, bool>));
            }
            catch
            {
                return (target, value) => field.SetValue(target, value ? BoxedTrue : BoxedFalse);
            }
        }
    }
}
