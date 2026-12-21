using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

namespace Ugevr
{
    // Main thread, before starting our runtime. Look only in already loaded
    // Unity modules. Package presence and XR enablement do not imply a device.
    internal static class ExistingXr
    {
        struct ActiveCheck
        {
            public readonly string FullName;
            public readonly Func<bool> Getter;

            public ActiveCheck(string fullName, Func<bool> getter)
            {
                FullName = fullName;
                Getter = getter;
            }
        }

        static readonly ActiveCheck[] EmptyChecks = new ActiveCheck[0];
        static readonly object CacheLock = new object();
        static bool assemblyLoadHooked;
        static int assemblyVersion = 1;
        static int cachedVersion;
        static ActiveCheck[] cachedChecks = EmptyChecks;

        static void EnsureAssemblyLoadHook()
        {
            if (assemblyLoadHooked) return;
            lock (CacheLock)
            {
                if (assemblyLoadHooked) return;
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
                assemblyLoadHooked = true;
            }
        }

        static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            Interlocked.Increment(ref assemblyVersion);
        }

        internal static void RequireInactive()
        {
            EnsureAssemblyLoadHook();
            int version = Thread.VolatileRead(ref assemblyVersion);
            if (version == cachedVersion)
            {
                RunCachedChecks(cachedChecks);
                return;
            }

            var loaded = AppDomain.CurrentDomain.GetAssemblies();
            var resolved = new List<ActiveCheck>(2);
            // Unity 2017.4 and 2019.4 ship both names. Their old VRSettings
            // getter is a throwing migration stub, even on a flat player.
            if (!CheckModules(loaded, "UnityEngine.XR.XRSettings", resolved))
                CheckModules(loaded, "UnityEngine.VR.VRSettings", resolved);

            cachedChecks = resolved.Count == 0 ? EmptyChecks : resolved.ToArray();
            cachedVersion = version;
        }

        static void RunCachedChecks(ActiveCheck[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
            {
                ActiveCheck check = checks[i];
                bool active;
                try
                {
                    active = check.Getter();
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException("Cannot read " + check.FullName +
                        ".isDeviceActive. Refusing to start a second XR runtime.", error);
                }
                if (active)
                    throw new InvalidOperationException(check.FullName +
                        ".isDeviceActive reports an active Unity XR device. Refusing to start a second XR runtime.");
            }
        }

        static bool CheckModules(Assembly[] loaded, string nameOfSettings, List<ActiveCheck> resolved)
        {
            bool observed = false;
            for (int i = 0; i < loaded.Length; i++)
            {
                Assembly assembly = loaded[i];
                string name = assembly.GetName().Name;
                if (name != "UnityEngine" && name != "UnityEngine.XRModule" &&
                    name != "UnityEngine.VRModule" && name != "UnityEngine.CoreModule") continue;

                // A facade may forward these types to an optional, unloaded assembly.
                Module module = assembly.ManifestModule;
                ActiveCheck check;
                if (CheckSettings(module.GetType(nameOfSettings, false, false), out check))
                {
                    observed = true;
                    resolved.Add(check);
                }
            }
            return observed;
        }

        internal static bool CheckSettings(Type settings)
        {
            ActiveCheck ignored;
            return CheckSettings(settings, out ignored);
        }

        static bool CheckSettings(Type settings, out ActiveCheck check)
        {
            check = default(ActiveCheck);
            if (settings == null) return false;
            Func<bool> boundGetter;
            bool active;
            try
            {
                var getter = settings.GetMethod("get_isDeviceActive",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                if (getter == null) return false;
                if (getter.ReturnType != typeof(bool) || getter.ContainsGenericParameters)
                    throw new InvalidOperationException("Unexpected Unity XR device getter signature.");
                boundGetter = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter, false);
                active = boundGetter != null ? boundGetter() : (bool)getter.Invoke(null, null);
                if (boundGetter == null)
                {
                    MethodInfo fallback = getter;
                    boundGetter = delegate { return (bool)fallback.Invoke(null, null); };
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("Cannot read " + settings.FullName +
                    ".isDeviceActive. Refusing to start a second XR runtime.", error);
            }
            if (active)
                throw new InvalidOperationException(settings.FullName +
                    ".isDeviceActive reports an active Unity XR device. Refusing to start a second XR runtime.");
            check = new ActiveCheck(settings.FullName, boundGetter);
            return true;
        }
    }
}
