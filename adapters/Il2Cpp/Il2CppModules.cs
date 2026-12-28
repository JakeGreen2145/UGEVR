#nullable enable
using System.Collections.Generic;

namespace Ugevr.Il2Cpp
{
    // Shared by offline inspection, process launch and the in-player clients.
    // The controller never references the bootstrap or loads the native modules.
    internal static class Il2CppModules
    {
        internal const string EnvEnableStereo = "UGEVR_IL2CPP_STEREO";
        internal const string EnvEnableCanvasInput = "UGEVR_IL2CPP_CANVAS_INPUT";
        internal const string EnvEnableCameraRig = "UGEVR_IL2CPP_CAMERA_RIG";
        internal const string EnvEnableSceneDiscovery = "UGEVR_IL2CPP_SCENE_DISCOVERY";
        internal const string EnvEnableDepthTexture = "UGEVR_IL2CPP_DEPTH_TEXTURE";
        internal const string EnvEnableAudioListener = "UGEVR_IL2CPP_AUDIO_LISTENER";
        internal const string EnvEnableTimePhysics = "UGEVR_IL2CPP_TIME_PHYSICS";
        internal const string EnvRefuseShippedOpenXr = "UGEVR_IL2CPP_REFUSE_SHIPPED_OPENXR";
        internal const string EnvHookProcessExit = "UGEVR_IL2CPP_HOOK_PROCESS_EXIT";
        internal const string EnvDetachOpenVr = "UGEVR_IL2CPP_DETACH_OPENVR";
        internal const string StereoDllFileName = "UgevrIl2CppStereoRuntime.dll";
        internal const string CanvasInputDllFileName = "UgevrIl2CppCanvasInput.dll";
        internal const string CameraRigDllFileName = "UgevrIl2CppCameraRig.dll";
        internal const string SceneDiscoveryDllFileName = "UgevrIl2CppSceneDiscovery.dll";
        internal const string DepthTextureDllFileName = "UgevrIl2CppDepthTexture.dll";
        internal const string AudioListenerDllFileName = "UgevrIl2CppAudioListener.dll";
        internal const string TimePhysicsDllFileName = "UgevrIl2CppTimePhysics.dll";
        internal const string RenderBridgeDllFileName = "UnityVRRenderBridge.dll";

        internal static readonly (string File, string Flag)[] Modules =
        {
            (StereoDllFileName, EnvEnableStereo),
            (CanvasInputDllFileName, EnvEnableCanvasInput),
            (CameraRigDllFileName, EnvEnableCameraRig),
            (SceneDiscoveryDllFileName, EnvEnableSceneDiscovery),
            (DepthTextureDllFileName, EnvEnableDepthTexture),
            (AudioListenerDllFileName, EnvEnableAudioListener),
            (TimePhysicsDllFileName, EnvEnableTimePhysics),
        };

        internal static readonly string[] SessionFlags = { EnvRefuseShippedOpenXr, EnvHookProcessExit, EnvDetachOpenVr };

        internal const string DomainGet = "il2cpp_domain_get", RuntimeInvoke = "il2cpp_runtime_invoke",
            ResolveIcall = "il2cpp_resolve_icall", ObjectNew = "il2cpp_object_new",
            GcHandleNew = "il2cpp_gchandle_new", GcHandleFree = "il2cpp_gchandle_free";
        internal static readonly string[] DirectIcallExports = { DomainGet, ResolveIcall, ObjectNew, GcHandleNew, GcHandleFree };

        // Always clear inherited flags. Optional modules and shutdown policy
        // may only be enabled alongside a verified stereo runtime.
        internal static void Configure(IDictionary<string, string?> environment, ISet<string>? verified)
        {
            if (verified != null && !verified.Contains(StereoDllFileName)) verified = null;
            foreach (var module in Modules)
            {
                if (verified != null && verified.Contains(module.File)) environment[module.Flag] = "1";
                else environment.Remove(module.Flag);
            }
            foreach (var flag in SessionFlags)
            {
                if (verified != null) environment[flag] = "1";
                else environment.Remove(flag);
            }
        }
    }
}
