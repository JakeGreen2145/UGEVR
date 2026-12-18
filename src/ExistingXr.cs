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
            var loaded=AppDomain.CurrentDomain.GetAssemblies();
            // Unity 2017.4 and 2019.4 ship both names. Their old VRSettings
            // getter is a throwing migration stub, even on a flat player.
            if(!CheckModules(loaded,"UnityEngine.XR.XRSettings"))
                CheckModules(loaded,"UnityEngine.VR.VRSettings");
        }

        static bool CheckModules(Assembly[] loaded,string nameOfSettings)
        {
            bool observed=false;
            foreach (Assembly assembly in loaded)
            {
                string name = assembly.GetName().Name;
                if (name != "UnityEngine" && name != "UnityEngine.XRModule" &&
                    name != "UnityEngine.VRModule" && name != "UnityEngine.CoreModule") continue;

                // A facade may forward these types to an optional, unloaded assembly.
                Module module = assembly.ManifestModule;
                observed|=CheckSettings(module.GetType(nameOfSettings, false, false));
            }
            return observed;
        }

        internal static bool CheckSettings(Type settings)
        {
            if (settings == null) return false;
            bool active;
            try
            {
                var getter = settings.GetMethod("get_isDeviceActive",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                if (getter == null) return false;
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
            return true;
        }
    }
}
