using System;
using System.Reflection;

namespace Ugevr
{
    // Main thread, before starting our runtime. Look only in already loaded
    // Unity modules. Package presence and XR enablement do not imply a device.
    internal static class ExistingXr
    {
        internal static void RequireInactive()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (name != "UnityEngine" && name != "UnityEngine.XRModule" &&
                    name != "UnityEngine.VRModule" && name != "UnityEngine.CoreModule") continue;

                // A facade may forward these types to an optional, unloaded assembly.
                Module module = assembly.ManifestModule;
                CheckSettings(module.GetType("UnityEngine.XR.XRSettings", false, false));
                CheckSettings(module.GetType("UnityEngine.VR.VRSettings", false, false));
            }
        }

        internal static void CheckSettings(Type settings)
        {
            if (settings == null) return;
            bool active;
            try
            {
                var getter = settings.GetMethod("get_isDeviceActive",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                if (getter == null) return;
                if (getter.ReturnType != typeof(bool) || getter.ContainsGenericParameters)
                    throw new InvalidOperationException("Unexpected Unity XR device getter signature.");
                active = (bool)getter.Invoke(null, null);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("Cannot read " + settings.FullName +
                    ".isDeviceActive. Refusing to start a second XR runtime.", error);
            }
            if (active)
                throw new InvalidOperationException(settings.FullName +
                    ".isDeviceActive reports an active Unity XR device. Refusing to start a second XR runtime.");
        }
    }
}
