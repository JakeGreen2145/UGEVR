using System;
using System.Collections;
using System.Reflection;
using System.Reflection.Emit;

namespace Ugevr
{
    // Bind once, then attach and detach the exact same delegate pair. The
    // second accessor may throw after registering its handler.
    internal sealed class SrpEventPair : IDisposable
    {
        readonly Action addBegin, removeBegin, addEnd, removeEnd;
        bool attached;

        internal SrpEventPair(Action addBegin, Action removeBegin, Action addEnd, Action removeEnd)
        {
            this.addBegin = addBegin;
            this.removeBegin = removeBegin;
            this.addEnd = addEnd;
            this.removeEnd = removeEnd;
        }

        internal static SrpEventPair Bind(Type manager, string suffix, Func<EventInfo, bool, Delegate> bind)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
            var begin = manager.GetEvent("begin" + suffix, flags);
            var end = manager.GetEvent("end" + suffix, flags);
            if (begin == null || end == null) return null;
            var before = bind(begin, true);
            var after = bind(end, false);
            if (before == null || after == null) return null;
            SrpReflection.BindStaticEvent(begin, before, out var addBegin, out var removeBegin);
            SrpReflection.BindStaticEvent(end, after, out var addEnd, out var removeEnd);
            return new SrpEventPair(addBegin, removeBegin, addEnd, removeEnd);
        }

        internal SrpEventPair Attach()
        {
            if (attached) return this;
            try
            {
                addBegin();
                addEnd();
                attached = true;
                return this;
            }
            catch
            {
                // Preserve the installation error even if cleanup also fails.
                try { removeEnd(); } catch { }
                try { removeBegin(); } catch { }
                throw;
            }
        }

        public void Dispose()
        {
            if (!attached) return;
            attached = false;
            try { removeEnd(); }
            finally { removeBegin(); }
        }
    }

    // The callback shape belongs to the installed pipeline. Bind once, then
    // retain its owner through setup, explicit release and pipeline swaps.
    internal sealed class SrpXrLayout
    {
        internal readonly MethodInfo Setter;
        readonly Type callbackType;
        Delegate callback;
        internal bool Active => callback != null;
        internal bool Mutating { get; private set; }

        SrpXrLayout(MethodInfo setter)
        {
            Setter = setter;
            callbackType = setter.GetParameters()[0].ParameterType;
        }

        internal static SrpXrLayout Bind(Type system, Type pass, BindingFlags flags, bool allowCustom)
        {
            if (pass.GetProperty("multipassId", flags)?.PropertyType != typeof(int) ||
                pass.GetProperty("cullingPassId", flags)?.PropertyType != typeof(int)) return null;
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var setter = allowCustom ? system.GetMethod("SetCustomLayout", stat) : null;
            if (setter?.GetParameters().Length != 1)
                setter = system.GetMethod("SetLayoutOverride", stat);
            return setter?.GetParameters().Length == 1 ? new SrpXrLayout(setter) : null;
        }

        internal bool TrySet(Delegate layout) => callbackType.IsInstanceOfType(layout) && Update(layout);

        internal void Clear()
        {
            if (Active) Update(null);
        }

        bool Update(Delegate layout)
        {
            // HDRP patches this setter to reject external SetupFrame(null)
            // resets. An explicit release must pass through the same patch.
            Mutating = true;
            callback = layout;
            try { Setter.Invoke(null, new object[] { layout }); return true; }
            catch { callback = null; return false; }
            finally { Mutating = false; }
        }
    }

    // Binds runtime-discovered SRP events/properties/methods to closed delegates once
    // at startup so per-eye HDRP/URP rendering avoids reflection invoke and bool boxing.
    internal static class SrpReflection
    {
        static readonly MethodInfo StaticEventOpMethod =
            typeof(SrpReflection).GetMethod("BindStaticEventOpGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo StaticObjectGetterMethod =
            typeof(SrpReflection).GetMethod("BindStaticObjectGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BoolSetterMethod =
            typeof(SrpReflection).GetMethod(nameof(BindBoolSetterGeneric), BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo GetterMethod =
            typeof(SrpReflection).GetMethod("BindGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo ObjectGetterMethod =
            typeof(SrpReflection).GetMethod("BindObjectGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo EnumEqualsMethod =
            typeof(SrpReflection).GetMethod("BindEnumEqualsGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo StaticArgIntMethod =
            typeof(SrpReflection).GetMethod("BindStaticArgIntGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo InstanceIntMethod =
            typeof(SrpReflection).GetMethod("BindInstanceIntGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo CopyMethod =
            typeof(SrpReflection).GetMethod("BindCopyGeneric", BindingFlags.Static | BindingFlags.NonPublic);

        internal static Type UnityType(string name, Assembly core = null) =>
            core?.GetType(name, false) ?? Type.GetType(name + ", UnityEngine.CoreModule", false) ??
            Type.GetType(name + ", UnityEngine", false);

        static Type[] Parameters(MethodInfo invoke)
        {
            var signature = invoke.GetParameters();
            var parameters = new Type[signature.Length];
            for (int i = 0; i < signature.Length; ++i) parameters[i] = signature[i].ParameterType;
            return parameters;
        }

        // Derive ref/out parameters and the result from the closed delegate once,
        // while installing the hook. The emitted method runs directly per eye.
        internal static DynamicMethod NewMethod(Type delegateType, string name)
        {
            var invoke = delegateType.GetMethod("Invoke");
            return new DynamicMethod(name, invoke.ReturnType, Parameters(invoke), typeof(SrpReflection).Module, true);
        }

        // Optional hooks fail closed. Required bindings use NewMethod directly
        // so the installer can report failures or select its own fallback.
        internal static T TryCompile<T>(string name, Action<ILGenerator> emit) where T : Delegate
        {
            try
            {
                var method = NewMethod(typeof(T), name);
                var il = method.GetILGenerator();
                emit(il);
                il.Emit(OpCodes.Ret);
                return (T)method.CreateDelegate(typeof(T));
            }
            catch { return null; }
        }

        internal static T BindStatic<T>(Type type, string name) where T : Delegate
        {
            var parameters = Parameters(typeof(T).GetMethod("Invoke"));
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, parameters, null);
            return (T)Delegate.CreateDelegate(typeof(T), method);
        }

        internal static MethodInfo FindSingleMethodByName(Type type, string name, BindingFlags flags)
        {
            MethodInfo found = null;
            var methods = type.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                if (methods[i].Name != name) continue;
                if (found != null) return null;
                found = methods[i];
            }
            return found;
        }

        internal static void BindStaticEvent(EventInfo hook, Delegate handler, out Action add, out Action remove)
        {
            var addMethod = hook.GetAddMethod();
            var removeMethod = hook.GetRemoveMethod();
            if (addMethod == null || removeMethod == null)
                throw new InvalidOperationException("Missing SRP event accessor: " + hook.Name);
            var binder = StaticEventOpMethod.MakeGenericMethod(hook.EventHandlerType);
            add = (Action)binder.Invoke(null, new object[] { addMethod, handler });
            remove = (Action)binder.Invoke(null, new object[] { removeMethod, handler });
        }

        static Action BindStaticEventOpGeneric<THandler>(MethodInfo accessor, Delegate handler)
            where THandler : class
        {
            var typedAccessor = (Action<THandler>)Delegate.CreateDelegate(typeof(Action<THandler>), accessor);
            var typedHandler = (THandler)(object)handler;
            return delegate { typedAccessor(typedHandler); };
        }

        internal static Func<object> BindPipelineGetter(Type graphics, bool allowLegacy)
        {
            if (graphics == null) return null;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
            var property = graphics.GetProperty("currentRenderPipeline", flags);
            if (property == null && allowLegacy)
                property = graphics.GetProperty("renderPipelineAsset", flags);
            var getter = property?.GetGetMethod(false);
            return getter == null || getter.ReturnType.IsValueType ? null : BindStaticObjectGetter(property);
        }

        internal static Func<object> BindStaticObjectGetter(PropertyInfo property)
        {
            var getter = property.GetGetMethod(false);
            if (getter == null || !getter.IsStatic || getter.ReturnType.IsValueType)
                throw new InvalidOperationException("Incompatible static SRP property getter: " + property.Name);
            var binder = StaticObjectGetterMethod.MakeGenericMethod(getter.ReturnType);
            return (Func<object>)binder.Invoke(null, new object[] { getter });
        }

        static Func<object> BindStaticObjectGetterGeneric<TResult>(MethodInfo getter)
            where TResult : class
        {
            var typed = (Func<TResult>)Delegate.CreateDelegate(typeof(Func<TResult>), getter);
            return delegate { return typed(); };
        }

        internal static Func<object, bool> BindEnabled(Type type) =>
            BindMemberGetter<bool>(type, "isActiveAndEnabled") ?? BindMemberGetter<bool>(type, "enabled");

        internal static Func<object, object> BindObjectMember(Type type, string name, bool includeNonPublic) =>
            BindObjectMember(type, name, includeNonPublic, out _);

        internal static Func<object, object> BindObjectMember(Type type, string name, bool includeNonPublic, out Type resultType)
        {
            var flags = BindingFlags.Instance | BindingFlags.Public |
                (includeNonPublic ? BindingFlags.NonPublic : 0);
            var prop = type.GetProperty(name, flags);
            if (prop != null && !prop.PropertyType.IsValueType && prop.GetIndexParameters().Length == 0 &&
                prop.GetGetMethod(includeNonPublic) != null)
            {
                resultType = prop.PropertyType;
                return BindObjectGetter(prop.DeclaringType, prop, includeNonPublic);
            }
            var field = type.GetField(name, flags);
            resultType = field?.FieldType;
            return field != null && !resultType.IsValueType ? BindFieldGetter<object>(field) : null;
        }

        internal static Func<object, IList> BindList(Type type, string name, bool includeNonPublic)
        {
            var get = BindObjectMember(type, name, includeNonPublic, out var memberType);
            if (get == null || !typeof(IList).IsAssignableFrom(memberType)) return null;
            return target => (IList)get(target);
        }

        // Only a public property is a control. Some post-processing adapters also
        // support a private setter or a known backing field supplied by the caller.
        internal static bool BindBoolMember(Type type, string name,
            out Func<object, bool> getter, out Action<object, bool> setter,
            bool compiledOnly = false, bool privateAccessors = false, FieldInfo preferredField = null)
        {
            getter = null;
            setter = null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            var field = preferredField;
            if (field?.FieldType != typeof(bool))
            {
                var prop = type.GetProperty(name, flags);
                if (prop?.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0 &&
                    prop.GetGetMethod(privateAccessors) != null && prop.GetSetMethod(privateAccessors) != null)
                {
                    getter = BindGetter<bool>(prop.DeclaringType, prop, privateAccessors);
                    setter = BindBoolSetter(prop.GetSetMethod(privateAccessors));
                    return true;
                }
                field = type.GetField(name, flags);
            }
            if (field?.FieldType != typeof(bool) || field.IsInitOnly) return false;
            getter = BindFieldGetter<bool>(field, !compiledOnly);
            setter = compiledOnly ? BindSetter<bool>(field) : BindBoolFieldSetter(field);
            return true;
        }

        internal static Action<object, bool> BindBoolSetter(MethodInfo setter) =>
            (Action<object, bool>)BoolSetterMethod.MakeGenericMethod(setter.DeclaringType)
                .Invoke(null, new object[] { setter });

        static Action<object, bool> BindBoolSetterGeneric<T>(MethodInfo setter)
        {
            var typed = (Action<T, bool>)Delegate.CreateDelegate(typeof(Action<T, bool>), setter);
            return (target, value) => typed((T)target, value);
        }

        internal static Func<object, T> BindMemberGetter<T>(Type type, string name, bool allowFallback = true)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            var property = type.GetProperty(name, flags);
            if (property != null && property.PropertyType == typeof(T) &&
                property.GetGetMethod(false) != null && property.GetIndexParameters().Length == 0)
                return BindGetter<T>(property.DeclaringType, property);
            var field = type.GetField(name, flags);
            return field != null && field.FieldType == typeof(T) ? BindFieldGetter<T>(field, allowFallback) : null;
        }

        // The hot-path guards require compiled access. Scanners that already
        // support reflection may opt into a fallback on restricted runtimes.
        internal static Func<object, T> BindFieldGetter<T>(FieldInfo field, bool allowFallback = true)
        {
            if (field.IsStatic || (field.FieldType != typeof(T) &&
                (field.FieldType.IsValueType || !typeof(T).IsAssignableFrom(field.FieldType))))
                throw new InvalidOperationException("Incompatible SRP field " + field.Name);
            try
            {
                var method = NewMethod(typeof(Func<object, T>), "Read_" + field.Name);
                var il = method.GetILGenerator();
                LoadInstance(il, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, T>)method.CreateDelegate(typeof(Func<object, T>));
            }
            catch when (allowFallback) { return target => (T)field.GetValue(target); }
        }

        internal static Func<object, int> TryBindIntOrEnumField(FieldInfo field)
        {
            if (field == null || field.IsStatic) return null;
            var type = field.FieldType;
            if (type == typeof(int)) return TryBindFieldGetter<int>(field);
            if (!type.IsEnum || Enum.GetUnderlyingType(type) != typeof(int)) return null;
            return TryCompile<Func<object, int>>("Read_" + field.Name, il =>
            {
                LoadInstance(il, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
            });
        }

        internal static Func<object, T> TryBindFieldGetter<T>(FieldInfo field)
        {
            if (field == null) return null;
            try { return BindFieldGetter<T>(field, false); }
            catch { return null; }
        }

        internal static Action<object, T> TryBindFieldSetter<T>(FieldInfo field)
        {
            if (field == null || field.IsStatic || field.IsInitOnly) return null;
            // Opaque slots (TAA components, URP shadow textures) still need a
            // checked cast to their runtime class. Never unbox a value here.
            if (field.FieldType != typeof(T) && (typeof(T) != typeof(object) || field.FieldType.IsValueType))
                return null;
            try { return CompileSetter<T>(field, null); }
            catch { return null; }
        }

        static void LoadInstance(ILGenerator il, Type type)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(type.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, type);
        }

        internal static Action<object, T> BindSetter<T>(MemberInfo member)
        {
            var field = member as FieldInfo;
            var property = member as PropertyInfo;
            var setter = property?.GetSetMethod(true);
            if (field != null ? field.IsStatic || field.FieldType != typeof(T)
                : setter == null || setter.IsStatic || property.PropertyType != typeof(T) || property.GetIndexParameters().Length != 0)
                throw new InvalidOperationException("Incompatible SRP setter " + member.Name);
            return CompileSetter<T>(field, setter);
        }

        static Action<object, T> CompileSetter<T>(FieldInfo field, MethodInfo setter)
        {
            var member = (MemberInfo)field ?? setter;
            var method = NewMethod(typeof(Action<object, T>), "Write_" + member.Name);
            var il = method.GetILGenerator();
            LoadInstance(il, member.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            if (field != null)
            {
                if (field.FieldType != typeof(T)) il.Emit(OpCodes.Castclass, field.FieldType);
                il.Emit(OpCodes.Stfld, field);
            }
            else il.Emit(setter.IsVirtual && !member.DeclaringType.IsValueType ? OpCodes.Callvirt : OpCodes.Call, setter);
            il.Emit(OpCodes.Ret);
            return (Action<object, T>)method.CreateDelegate(typeof(Action<object, T>));
        }

        static readonly object BoxedTrue = true, BoxedFalse = false;

        internal static Action<object, bool> BindBoolFieldSetter(FieldInfo field)
        {
            try { return BindSetter<bool>(field); }
            catch { return (target, value) => field.SetValue(target, value ? BoxedTrue : BoxedFalse); }
        }

        internal static Func<object, TResult> BindGetter<TResult>(Type instanceType, PropertyInfo property, bool nonPublic = false)
        {
            var getter = property.GetGetMethod(nonPublic);
            if (getter == null || getter.IsStatic || getter.ReturnType != typeof(TResult))
                throw new InvalidOperationException("Incompatible SRP property getter: " + property.Name);
            var binder = GetterMethod.MakeGenericMethod(instanceType, typeof(TResult));
            return (Func<object, TResult>)binder.Invoke(null, new object[] { getter });
        }

        static Func<object, TResult> BindGetterGeneric<TInstance, TResult>(MethodInfo getter)
        {
            var typed = (Func<TInstance, TResult>)Delegate.CreateDelegate(typeof(Func<TInstance, TResult>), getter);
            return delegate(object target) { return typed((TInstance)target); };
        }

        internal static Func<object, object> BindObjectGetter(Type instanceType, PropertyInfo property, bool nonPublic = false)
        {
            var getter = property.GetGetMethod(nonPublic);
            if (getter == null || getter.IsStatic || getter.ReturnType.IsValueType)
                throw new InvalidOperationException("Incompatible SRP object property getter: " + property.Name);
            var binder = ObjectGetterMethod.MakeGenericMethod(instanceType, getter.ReturnType);
            return (Func<object, object>)binder.Invoke(null, new object[] { getter });
        }

        static Func<object, object> BindObjectGetterGeneric<TInstance, TResult>(MethodInfo getter)
            where TResult : class
        {
            var typed = (Func<TInstance, TResult>)Delegate.CreateDelegate(typeof(Func<TInstance, TResult>), getter);
            return delegate(object target) { return typed((TInstance)target); };
        }

        internal static Func<object, bool> BindEnumEquals(Type instanceType, PropertyInfo property, object expected)
        {
            var getter = property.GetGetMethod(false);
            if (getter == null || getter.IsStatic || !getter.ReturnType.IsEnum || expected == null || expected.GetType() != getter.ReturnType)
                throw new InvalidOperationException("Incompatible SRP enum property getter: " + property.Name);
            var binder = EnumEqualsMethod.MakeGenericMethod(instanceType, getter.ReturnType);
            return (Func<object, bool>)binder.Invoke(null, new object[] { getter, expected });
        }

        static Func<object, bool> BindEnumEqualsGeneric<TInstance, TEnum>(MethodInfo getter, object expected)
            where TEnum : struct
        {
            var typed = (Func<TInstance, TEnum>)Delegate.CreateDelegate(typeof(Func<TInstance, TEnum>), getter);
            var targetValue = (TEnum)expected;
            var comparer = System.Collections.Generic.EqualityComparer<TEnum>.Default;
            return delegate(object target) { return comparer.Equals(typed((TInstance)target), targetValue); };
        }

        internal static Func<TArg, int, object> BindStaticArgIntFunc<TArg>(MethodInfo method)
        {
            if (method == null || !method.IsStatic || method.ReturnType.IsValueType)
                throw new InvalidOperationException("Incompatible static SRP lookup method.");
            var binder = StaticArgIntMethod.MakeGenericMethod(typeof(TArg), method.ReturnType);
            return (Func<TArg, int, object>)binder.Invoke(null, new object[] { method });
        }

        static Func<TArg, int, object> BindStaticArgIntGeneric<TArg, TResult>(MethodInfo method)
            where TResult : class
        {
            var typed = (Func<TArg, int, TResult>)Delegate.CreateDelegate(typeof(Func<TArg, int, TResult>), method);
            return delegate(TArg arg0, int arg1) { return typed(arg0, arg1); };
        }

        internal static Func<object, int, object> BindInstanceIntFunc(Type instanceType, MethodInfo method)
        {
            if (method == null || method.IsStatic || method.ReturnType.IsValueType)
                throw new InvalidOperationException("Incompatible instance SRP int method.");
            var binder = InstanceIntMethod.MakeGenericMethod(instanceType, method.ReturnType);
            return (Func<object, int, object>)binder.Invoke(null, new object[] { method });
        }

        static Func<object, int, object> BindInstanceIntGeneric<TInstance, TResult>(MethodInfo method)
            where TResult : class
        {
            var typed = (Func<TInstance, int, TResult>)Delegate.CreateDelegate(typeof(Func<TInstance, int, TResult>), method);
            return delegate(object target, int arg) { return typed((TInstance)target, arg); };
        }

        internal static Action<object, object> BindSameTypeAction(Type instanceType, MethodInfo method)
        {
            var binder = CopyMethod.MakeGenericMethod(instanceType);
            return (Action<object, object>)binder.Invoke(null, new object[] { method });
        }

        static Action<object, object> BindCopyGeneric<TInstance>(MethodInfo method)
        {
            var typed = (Action<TInstance, TInstance>)Delegate.CreateDelegate(typeof(Action<TInstance, TInstance>), method);
            return delegate(object target, object arg) { typed((TInstance)target, (TInstance)arg); };
        }
    }
}
