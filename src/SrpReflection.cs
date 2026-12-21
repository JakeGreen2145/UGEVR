using System;
using System.Reflection;

namespace Ugevr
{
    // Binds runtime-discovered SRP events/properties/methods to closed delegates once
    // at startup so per-eye HDRP/URP rendering avoids reflection invoke and bool boxing.
    internal static class SrpReflection
    {
        static readonly MethodInfo StaticEventOpMethod =
            typeof(SrpReflection).GetMethod("BindStaticEventOpGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo GetterMethod =
            typeof(SrpReflection).GetMethod("BindGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo CopyMethod =
            typeof(SrpReflection).GetMethod("BindCopyGeneric", BindingFlags.Static | BindingFlags.NonPublic);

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

        internal static Func<object, TResult> BindGetter<TResult>(Type instanceType, PropertyInfo property)
        {
            var getter = property.GetGetMethod(false);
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
