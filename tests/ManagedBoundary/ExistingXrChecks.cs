using System;
using System.Reflection;
using System.Reflection.Emit;
using Ugevr;

internal static class ExistingXrChecks
{
    private static class Missing
    {
        public static bool enabled { get { throw new Exception("Enablement is not activity."); } }
    }
    private static class Inactive
    {
        public static bool enabled { get { return true; } }
        public static bool isDeviceActive { get { return false; } }
    }
    private static class Active
    {
        public static bool isDeviceActive { get { return true; } }
    }
    private static class Unreadable
    {
        public static bool isDeviceActive { get { throw new NotSupportedException(); } }
    }
    private static class WrongType
    {
        public static int isDeviceActive { get { return 0; } }
    }

    private static void ExpectRefusal(Type settings, bool readFailure)
    {
        try { ExistingXr.CheckSettings(settings); }
        catch (InvalidOperationException error)
        {
            if ((error.InnerException != null) != readFailure || !error.Message.Contains("isDeviceActive"))
                throw new Exception("Incorrect XR refusal for " + settings.Name, error);
            return;
        }
        throw new Exception("Missing XR refusal for " + settings.Name);
    }

    internal static void Run()
    {
        ExistingXr.RequireInactive();
        ExistingXr.CheckSettings(null);
        ExistingXr.CheckSettings(typeof(Missing));
        ExistingXr.CheckSettings(typeof(Inactive));
        ExpectRefusal(typeof(Active), false);
        ExpectRefusal(typeof(Unreadable), true);
        ExpectRefusal(typeof(WrongType), true);

        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("UnityEngine.VRModule"), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("fixture");
        var legacy = module.DefineType("UnityEngine.VR.VRSettings", TypeAttributes.Public);
        var stub = legacy.DefineMethod("get_isDeviceActive", MethodAttributes.Public | MethodAttributes.Static,
            typeof(bool), Type.EmptyTypes).GetILGenerator();
        stub.Emit(OpCodes.Newobj, typeof(NotSupportedException).GetConstructor(Type.EmptyTypes));
        stub.Emit(OpCodes.Throw);
        legacy.CreateType();
        bool refused = false;
        try { ExistingXr.RequireInactive(); }
        catch (InvalidOperationException error) when (error.InnerException != null &&
            error.Message.Contains("UnityEngine.VR.VRSettings.isDeviceActive")) { refused = true; }
        if (!refused) throw new Exception("Unreadable legacy-only XR was admitted.");

        var settings = module.DefineType("UnityEngine.XR.XRSettings", TypeAttributes.Public);
        var device = settings.DefineField("Active",typeof(bool),FieldAttributes.Public | FieldAttributes.Static);
        var getter = settings.DefineMethod("get_isDeviceActive", MethodAttributes.Public | MethodAttributes.Static,
            typeof(bool), Type.EmptyTypes);
        var body = getter.GetILGenerator();
        body.Emit(OpCodes.Ldsfld, device);
        body.Emit(OpCodes.Ret);
        var modern = settings.CreateType();
        ExistingXr.RequireInactive(); // Modern inactive plus the obsolete throwing alias.
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) ExistingXr.RequireInactive();
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        if (allocAfter != allocBefore)
            throw new Exception("ExistingXr.RequireInactive allocated " + (allocAfter - allocBefore) + " bytes in hot path.");
        modern.GetField("Active").SetValue(null,true);
        try { ExistingXr.RequireInactive(); }
        catch (InvalidOperationException error) when (error.InnerException == null &&
            error.Message.Contains("UnityEngine.XR.XRSettings.isDeviceActive")) { return; }
        throw new Exception("Startup missed an active device in the loaded VR module");
    }
}
