using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum Il2CppVrBootstrapStatus : int
    {
        Ok = 0,
        Disabled = 1,
        AlreadyStarted = 2,
        NotStarted = 3,
        Disposed = 4,
        WrongThread = 5,
        Busy = 6,
        InvalidArgument = 7,
        InvalidPluginDirectory = 8,
        MissingNativeDll = 9,
        DllLoadFailed = 10,
        InitializeFailed = 11,
        PartialShutdown = 12,
        ShippedXrConflict = 13,
        MissingGameAssemblyExports = 14,
    }

    [Flags]
    public enum Il2CppVrSubsystemMask : uint
    {
        None = 0u,
        Stereo = 1u << 0,
        CanvasInput = 1u << 1,
        CameraRig = 1u << 2,
        SceneDiscovery = 1u << 3,
        DepthTexture = 1u << 4,
        AudioListener = 1u << 5,
        TimePhysics = 1u << 6,
        All = Stereo | CanvasInput | CameraRig | SceneDiscovery | DepthTexture | AudioListener | TimePhysics,
    }

    public struct Il2CppVrBootstrapOptions
    {
        public string PluginDirectory;
        public bool EnableStereo;
        public bool EnableCanvasInput;
        public bool EnableCameraRig;
        public bool EnableSceneDiscovery;
        public bool EnableDepthTexture;
        public bool EnableAudioListener;
        public bool EnableTimePhysics;
        public bool RefuseIfShippedOpenXrLoaded;
        public bool HookProcessExit;
        public bool AutoDetachOpenVr;
        public Action RuntimeDetachCallback;

        public Il2CppVrSubsystemMask GetEnabledMask()
        {
            if (!EnableStereo) return Il2CppVrSubsystemMask.None;
            Il2CppVrSubsystemMask mask = Il2CppVrSubsystemMask.Stereo;
            if (EnableCanvasInput) mask |= Il2CppVrSubsystemMask.CanvasInput;
            if (EnableCameraRig) mask |= Il2CppVrSubsystemMask.CameraRig;
            if (EnableSceneDiscovery) mask |= Il2CppVrSubsystemMask.SceneDiscovery;
            if (EnableDepthTexture) mask |= Il2CppVrSubsystemMask.DepthTexture;
            if (EnableAudioListener) mask |= Il2CppVrSubsystemMask.AudioListener;
            if (EnableTimePhysics) mask |= Il2CppVrSubsystemMask.TimePhysics;
            return mask;
        }

        public static bool IsEnvFlagEnabled(string envVarName)
        {
            string val = Environment.GetEnvironmentVariable(envVarName);
            return string.Equals(val, "1", StringComparison.Ordinal);
        }

        public static Il2CppVrBootstrapOptions FromEnvironment(string pluginDirectory)
        {
            Il2CppVrBootstrapOptions opts = default;
            opts.PluginDirectory = pluginDirectory;
            if (!IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableStereo))
            {
                return opts;
            }
            opts.EnableStereo = true;
            opts.EnableCanvasInput = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableCanvasInput);
            opts.EnableCameraRig = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableCameraRig);
            opts.EnableSceneDiscovery = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableSceneDiscovery);
            opts.EnableDepthTexture = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableDepthTexture);
            opts.EnableAudioListener = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableAudioListener);
            opts.EnableTimePhysics = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvEnableTimePhysics);
            opts.RefuseIfShippedOpenXrLoaded = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvRefuseShippedOpenXr);
            opts.AutoDetachOpenVr = IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvDetachOpenVr);
            opts.HookProcessExit = opts.AutoDetachOpenVr || IsEnvFlagEnabled(Il2CppVrRuntimeBootstrap.EnvHookProcessExit);
            return opts;
        }
    }

    public struct Il2CppVrBootstrapPreflightResult
    {
        public Il2CppVrBootstrapStatus Status;
        public Il2CppVrSubsystemMask RequestedSubsystems;
        public Il2CppVrSubsystemMask MissingSubsystemDll;
        public bool HasDomainGet;
        public bool HasRuntimeInvoke;
        public bool HasResolveIcall;
        public bool HasObjectNew;
        public bool HasGcHandleNew;
        public bool HasGcHandleFree;
        public bool ShippedOpenXrLoaded;
        public bool OpenXrLoaderLoaded;
        public bool AllDirectIcallCoreExportsPresent =>
            HasDomainGet && HasResolveIcall && HasObjectNew && HasGcHandleNew && HasGcHandleFree;
    }

    public struct Il2CppVrBootstrapStartResult
    {
        public Il2CppVrBootstrapStatus Status;
        public Il2CppVrSubsystemMask EnabledSubsystems;
        public Il2CppVrSubsystemMask FailedSubsystem;
        public Il2CppVrSessionInitResult InitResult;
        public bool HasInitResult;
        public bool ShippedOpenXrLoaded;
        public bool OpenXrLoaderLoaded;
    }

    public struct Il2CppVrBootstrapDiagnostics
    {
        public bool Started;
        public bool DisposePending;
        public bool Disposed;
        public bool RetainedNativeLibraryOnDispose;
        public bool ShippedOpenXrLoaded;
        public bool OpenXrLoaderLoaded;
        public bool RuntimeDetachInvoked;
        public bool RenderBridgeDetachAttempted;
        public int LastRuntimeDetachCode;
        public int OwnerManagedThreadId;
        public Il2CppVrSubsystemMask EnabledSubsystems;
        public Il2CppVrSubsystemMask LastFailedSubsystem;
        public Il2CppVrBootstrapStatus LastStatus;
        public ulong StartAttempts;
        public ulong SuccessfulStarts;
        public ulong FailedStarts;
        public ulong ShutdownAttempts;
        public ulong ShutdownPartialFailures;
        public ulong RuntimeDetachFailures;
        public Il2CppVrSessionDiagnostics SessionDiagnostics;
        public bool HasSessionDiagnostics;
    }

    // Opt-in, zero-allocation fail-closed bootstrap host for real IL2CPP game hosts standing up
    // the full 7-DLL Pillar #1 -> Pillar #3 VR stack:
    //   - UGEVR_IL2CPP_STEREO=1 (required; default OFF -> returns Disabled with 0 B alloc)
    //   - UGEVR_IL2CPP_CANVAS_INPUT=1 (optional)
    //   - UGEVR_IL2CPP_CAMERA_RIG=1 (optional)
    //   - UGEVR_IL2CPP_SCENE_DISCOVERY=1 (optional)
    //   - UGEVR_IL2CPP_DEPTH_TEXTURE=1 (optional)
    //   - UGEVR_IL2CPP_AUDIO_LISTENER=1 (optional)
    //   - UGEVR_IL2CPP_TIME_PHYSICS=1 (optional)
    //
    // Validates all enabled DLL paths before loading any native library, rolls back completely on
    // load/init failure (zero leaked DLL handles), and preserves deferred Dispose() / retryable
    // Shutdown() custody across all 7 subsystems until every GPU lease and GC handle retires cleanly.
    public sealed class Il2CppVrRuntimeBootstrap : IDisposable
    {
        public const string EnvEnableStereo = "UGEVR_IL2CPP_STEREO";
        public const string EnvEnableCanvasInput = "UGEVR_IL2CPP_CANVAS_INPUT";
        public const string EnvEnableCameraRig = "UGEVR_IL2CPP_CAMERA_RIG";
        public const string EnvEnableSceneDiscovery = "UGEVR_IL2CPP_SCENE_DISCOVERY";
        public const string EnvEnableDepthTexture = "UGEVR_IL2CPP_DEPTH_TEXTURE";
        public const string EnvEnableAudioListener = "UGEVR_IL2CPP_AUDIO_LISTENER";
        public const string EnvEnableTimePhysics = "UGEVR_IL2CPP_TIME_PHYSICS";
        public const string EnvRefuseShippedOpenXr = "UGEVR_IL2CPP_REFUSE_SHIPPED_OPENXR";
        public const string EnvHookProcessExit = "UGEVR_IL2CPP_HOOK_PROCESS_EXIT";
        public const string EnvDetachOpenVr = "UGEVR_IL2CPP_DETACH_OPENVR";

        public static readonly string[] AllEnvironmentVariables =
        {
            EnvEnableStereo,
            EnvEnableCanvasInput,
            EnvEnableCameraRig,
            EnvEnableSceneDiscovery,
            EnvEnableDepthTexture,
            EnvEnableAudioListener,
            EnvEnableTimePhysics,
            EnvRefuseShippedOpenXr,
            EnvHookProcessExit,
            EnvDetachOpenVr,
        };

        public const string StereoDllFileName = "UgevrIl2CppStereoRuntime.dll";
        public const string CanvasInputDllFileName = "UgevrIl2CppCanvasInput.dll";
        public const string CameraRigDllFileName = "UgevrIl2CppCameraRig.dll";
        public const string SceneDiscoveryDllFileName = "UgevrIl2CppSceneDiscovery.dll";
        public const string DepthTextureDllFileName = "UgevrIl2CppDepthTexture.dll";
        public const string AudioListenerDllFileName = "UgevrIl2CppAudioListener.dll";
        public const string TimePhysicsDllFileName = "UgevrIl2CppTimePhysics.dll";
        public const string RenderBridgeDllFileName = "UnityVRRenderBridge.dll";
        public const string RenderBridgeDetachExportName = "UgevrDetachOpenVrRuntime";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr GetModuleHandleW(string lpModuleName);

        // Deterministic offline test seams for simulating loaded XR conflict modules
        // and UnityVRRenderBridge.dll!UgevrDetachOpenVrRuntime without loading DLLs.
        internal Func<string, bool> ModuleLoadedProbeForTest;
        internal Func<int> RenderBridgeDetachProbeForTest;

        readonly object bootstrapLock = new object();
        volatile Il2CppVrSessionOrchestrator activeOrchestrator;
        volatile bool started;
        volatile bool disposePending;
        volatile bool disposed;
        bool inLifecycleCall;
        int lifecycleCallThreadId;
        int ownerManagedThreadId;
        bool shippedOpenXrLoaded;
        bool openXrLoaderLoaded;
        bool runtimeDetachInvoked;
        bool autoDetachOpenVr;
        bool renderBridgeDetachAttempted;
        int lastRuntimeDetachCode;
        Action runtimeDetachCallback;
        EventHandler processExitHandler;

        Il2CppVrSubsystemMask enabledSubsystems;
        Il2CppVrSubsystemMask lastFailedSubsystem;
        Il2CppVrBootstrapStatus lastStatus;
        ulong startAttempts;
        ulong successfulStarts;
        ulong failedStarts;
        ulong shutdownAttempts;
        ulong shutdownPartialFailures;
        ulong runtimeDetachFailures;

        public Il2CppVrSessionOrchestrator Orchestrator { get { return activeOrchestrator; } }
        public bool IsStarted { get { return started; } }
        public bool IsDisposePending { get { return disposePending; } }
        public bool IsDisposed { get { return disposed; } }

        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                Il2CppVrSessionOrchestrator orch;
                bool pending;
                lock (bootstrapLock)
                {
                    orch = activeOrchestrator;
                    pending = disposePending && !disposed;
                }
                return pending || (orch != null && orch.RetainedNativeLibraryOnDispose);
            }
        }

        public static bool IsEnabledByEnvironment()
        {
            return Il2CppVrBootstrapOptions.IsEnvFlagEnabled(EnvEnableStereo);
        }

        static bool IsNativeModuleLoaded(string moduleName, Func<string, bool> testProbe)
        {
            if (testProbe != null) return testProbe(moduleName);
            return OperatingSystem.IsWindows() && GetModuleHandleW(moduleName) != IntPtr.Zero;
        }

        // Read-only, fail-closed preflight validating plugin directory, GameAssembly exports,
        // required native runtime DLLs, and in-process OpenXR conflict modules before loading
        // any UGEVR native library.
        public Il2CppVrBootstrapStatus Preflight(
            in Il2CppVrBootstrapOptions options,
            IntPtr gameAssemblyModule,
            out Il2CppVrBootstrapPreflightResult result)
        {
            return PreflightCore(in options, gameAssemblyModule, ModuleLoadedProbeForTest, out result);
        }

        public static Il2CppVrBootstrapStatus PreflightStatic(
            in Il2CppVrBootstrapOptions options,
            IntPtr gameAssemblyModule,
            out Il2CppVrBootstrapPreflightResult result)
        {
            return PreflightCore(in options, gameAssemblyModule, null, out result);
        }

        static Il2CppVrBootstrapStatus PreflightCore(
            in Il2CppVrBootstrapOptions options,
            IntPtr gameAssemblyModule,
            Func<string, bool> moduleProbe,
            out Il2CppVrBootstrapPreflightResult result)
        {
            result = default;
            if (!options.EnableStereo)
            {
                result.Status = Il2CppVrBootstrapStatus.Disabled;
                return Il2CppVrBootstrapStatus.Disabled;
            }

            Il2CppVrSubsystemMask requestedMask = options.GetEnabledMask();
            result.RequestedSubsystems = requestedMask;
            result.ShippedOpenXrLoaded = IsNativeModuleLoaded("UnityOpenXR.dll", moduleProbe);
            result.OpenXrLoaderLoaded = IsNativeModuleLoaded("openxr_loader.dll", moduleProbe);

            if (string.IsNullOrWhiteSpace(options.PluginDirectory) || !Directory.Exists(options.PluginDirectory))
            {
                result.Status = Il2CppVrBootstrapStatus.InvalidPluginDirectory;
                result.MissingSubsystemDll = Il2CppVrSubsystemMask.Stereo;
                return result.Status;
            }

            if (gameAssemblyModule == IntPtr.Zero)
            {
                result.Status = Il2CppVrBootstrapStatus.InvalidArgument;
                return result.Status;
            }

            result.HasDomainGet = NativeLibrary.TryGetExport(gameAssemblyModule, "il2cpp_domain_get", out _);
            result.HasRuntimeInvoke = NativeLibrary.TryGetExport(gameAssemblyModule, "il2cpp_runtime_invoke", out _);
            result.HasResolveIcall = NativeLibrary.TryGetExport(gameAssemblyModule, "il2cpp_resolve_icall", out _);
            result.HasObjectNew = NativeLibrary.TryGetExport(gameAssemblyModule, "il2cpp_object_new", out _);
            result.HasGcHandleNew = NativeLibrary.TryGetExport(gameAssemblyModule, "il2cpp_gchandle_new", out _);
            result.HasGcHandleFree = NativeLibrary.TryGetExport(gameAssemblyModule, "il2cpp_gchandle_free", out _);

            if (!result.AllDirectIcallCoreExportsPresent)
            {
                result.Status = Il2CppVrBootstrapStatus.MissingGameAssemblyExports;
                return result.Status;
            }

            if (options.RefuseIfShippedOpenXrLoaded && (result.ShippedOpenXrLoaded || result.OpenXrLoaderLoaded))
            {
                result.Status = Il2CppVrBootstrapStatus.ShippedXrConflict;
                return result.Status;
            }

            result.MissingSubsystemDll = ResolveDlls(options.PluginDirectory, requestedMask, out _);
            return result.Status = result.MissingSubsystemDll == Il2CppVrSubsystemMask.None
                ? Il2CppVrBootstrapStatus.Ok : Il2CppVrBootstrapStatus.MissingNativeDll;
        }

        // Preflight and startup must report the same first missing plugin,
        // before any DLL is loaded. Disabled subsystems have no path.
        static Il2CppVrSubsystemMask ResolveDlls(string directory, Il2CppVrSubsystemMask requested,
            out (string Stereo, string Canvas, string Rig, string Scene, string Depth, string Audio, string Time) paths)
        {
            var missing = Il2CppVrSubsystemMask.None;
            string Resolve(Il2CppVrSubsystemMask subsystem, string file)
            {
                if (missing != Il2CppVrSubsystemMask.None || (requested & subsystem) == 0) return null;
                string path = Path.Combine(directory, file);
                if (!File.Exists(path)) missing = subsystem;
                return path;
            }

            paths = (Resolve(Il2CppVrSubsystemMask.Stereo, StereoDllFileName),
                Resolve(Il2CppVrSubsystemMask.CanvasInput, CanvasInputDllFileName),
                Resolve(Il2CppVrSubsystemMask.CameraRig, CameraRigDllFileName),
                Resolve(Il2CppVrSubsystemMask.SceneDiscovery, SceneDiscoveryDllFileName),
                Resolve(Il2CppVrSubsystemMask.DepthTexture, DepthTextureDllFileName),
                Resolve(Il2CppVrSubsystemMask.AudioListener, AudioListenerDllFileName),
                Resolve(Il2CppVrSubsystemMask.TimePhysics, TimePhysicsDllFileName));
            return missing;
        }

        // Invokes UnityVRRenderBridge.dll!UgevrDetachOpenVrRuntime ONLY if the render bridge
        // is already loaded in-process (never calls LoadLibrary during shutdown/ProcessExit).
        // Returns 0 on success, -1 if the render bridge or export is not loaded, or the
        // native bridge status code returned by UgevrDetachOpenVrRuntime.
        public static unsafe int TryDetachLoadedRenderBridgeOpenVr()
        {
            if (!OperatingSystem.IsWindows()) return -1;
            IntPtr module = GetModuleHandleW(RenderBridgeDllFileName);
            if (module == IntPtr.Zero) return -1;
            if (!NativeLibrary.TryGetExport(module, RenderBridgeDetachExportName, out IntPtr exportPtr) || exportPtr == IntPtr.Zero)
                return -1;
            delegate* unmanaged[Cdecl]<int> detachFn = (delegate* unmanaged[Cdecl]<int>)exportPtr;
            return detachFn();
        }

        void InvokeRuntimeDetachOnce()
        {
            Action callback = null;
            bool detachBridge = false;
            lock (bootstrapLock)
            {
                if (runtimeDetachInvoked) return;
                if (runtimeDetachCallback == null && !autoDetachOpenVr) return;
                runtimeDetachInvoked = true;
                callback = runtimeDetachCallback;
                detachBridge = autoDetachOpenVr;
            }
            if (callback != null)
            {
                try
                {
                    callback();
                }
                catch
                {
                    lock (bootstrapLock)
                    {
                        runtimeDetachFailures++;
                    }
                }
            }
            if (detachBridge)
            {
                int code = -1;
                bool threw = false;
                try
                {
                    Func<int> probe = RenderBridgeDetachProbeForTest;
                    code = probe != null ? probe() : TryDetachLoadedRenderBridgeOpenVr();
                }
                catch
                {
                    threw = true;
                }
                lock (bootstrapLock)
                {
                    renderBridgeDetachAttempted = true;
                    lastRuntimeDetachCode = code;
                    if (threw || code != 0)
                    {
                        runtimeDetachFailures++;
                    }
                }
            }
        }

        EventHandler DetachProcessExitHandlerLocked()
        {
            EventHandler handler = processExitHandler;
            processExitHandler = null;
            return handler;
        }

        void OnProcessExit(object sender, EventArgs e)
        {
            // During process termination, cleanly detach the VR runtime (e.g., ClearLastSubmittedFrame
            // + VR_Shutdown) so external compositor processes do not linger, while never calling
            // NativeLibrary.Free() under CLR shutdown.
            InvokeRuntimeDetachOnce();
        }

        // Exposed internally so offline contract tests can exercise the exact ProcessExit detach path
        // without terminating the test runner process.
        internal void TriggerProcessExitForTest()
        {
            OnProcessExit(this, EventArgs.Empty);
        }

        public Il2CppVrBootstrapStatus TryStartFromEnvironment(
            string pluginDirectory,
            in Il2CppVrSessionInitRequest initRequest,
            out Il2CppVrBootstrapStartResult result)
        {
            Il2CppVrBootstrapOptions options = Il2CppVrBootstrapOptions.FromEnvironment(pluginDirectory);
            return TryStart(in options, in initRequest, out result);
        }

        public Il2CppVrBootstrapStatus TryStart(
            in Il2CppVrBootstrapOptions options,
            in Il2CppVrSessionInitRequest initRequest,
            out Il2CppVrBootstrapStartResult result)
        {
            result = default;

            // Zero-allocation fast path when master opt-in flag is disabled.
            if (!options.EnableStereo)
            {
                result.Status = Il2CppVrBootstrapStatus.Disabled;
                lock (bootstrapLock)
                {
                    lastStatus = Il2CppVrBootstrapStatus.Disabled;
                    lastFailedSubsystem = Il2CppVrSubsystemMask.None;
                }
                return Il2CppVrBootstrapStatus.Disabled;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            lock (bootstrapLock)
            {
                if (disposed || disposePending)
                {
                    result.Status = Il2CppVrBootstrapStatus.Disposed;
                    lastStatus = Il2CppVrBootstrapStatus.Disposed;
                    return Il2CppVrBootstrapStatus.Disposed;
                }
                if (inLifecycleCall)
                {
                    result.Status = Il2CppVrBootstrapStatus.Busy;
                    return Il2CppVrBootstrapStatus.Busy;
                }
                if (started || activeOrchestrator != null)
                {
                    result.Status = Il2CppVrBootstrapStatus.AlreadyStarted;
                    return Il2CppVrBootstrapStatus.AlreadyStarted;
                }
                inLifecycleCall = true;
                lifecycleCallThreadId = callerTid;
                startAttempts++;
            }

            Il2CppVrSubsystemMask requestedMask = options.GetEnabledMask();
            result.EnabledSubsystems = requestedMask;

            Il2CppVrSessionOrchestrator createdOrch = null;
            Il2CppVrBootstrapStatus finalStatus = Il2CppVrBootstrapStatus.InitializeFailed;
            Il2CppVrSubsystemMask failedSubsys = Il2CppVrSubsystemMask.None;
            bool committed = false;

            try
            {
                if (string.IsNullOrWhiteSpace(options.PluginDirectory) || !Directory.Exists(options.PluginDirectory))
                {
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    return finalStatus = Il2CppVrBootstrapStatus.InvalidPluginDirectory;
                }

                if (initRequest.StereoGameAssemblyModule == IntPtr.Zero)
                {
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    return finalStatus = Il2CppVrBootstrapStatus.InvalidArgument;
                }

                if (!NativeLibrary.TryGetExport(initRequest.StereoGameAssemblyModule, "il2cpp_domain_get", out _) ||
                    !NativeLibrary.TryGetExport(initRequest.StereoGameAssemblyModule, "il2cpp_resolve_icall", out _) ||
                    !NativeLibrary.TryGetExport(initRequest.StereoGameAssemblyModule, "il2cpp_object_new", out _) ||
                    !NativeLibrary.TryGetExport(initRequest.StereoGameAssemblyModule, "il2cpp_gchandle_new", out _) ||
                    !NativeLibrary.TryGetExport(initRequest.StereoGameAssemblyModule, "il2cpp_gchandle_free", out _))
                {
                    finalStatus = Il2CppVrBootstrapStatus.MissingGameAssemblyExports;
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    result.Status = finalStatus;
                    result.FailedSubsystem = failedSubsys;
                    return finalStatus;
                }

                bool openXrLoaded = IsNativeModuleLoaded("UnityOpenXR.dll", ModuleLoadedProbeForTest);
                bool openXrLoader = IsNativeModuleLoaded("openxr_loader.dll", ModuleLoadedProbeForTest);
                result.ShippedOpenXrLoaded = openXrLoaded;
                result.OpenXrLoaderLoaded = openXrLoader;
                if (options.RefuseIfShippedOpenXrLoaded && (openXrLoaded || openXrLoader))
                {
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    return finalStatus = Il2CppVrBootstrapStatus.ShippedXrConflict;
                }

                failedSubsys = ResolveDlls(options.PluginDirectory, requestedMask, out var paths);
                if (failedSubsys != Il2CppVrSubsystemMask.None)
                    return finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;

                // Construct orchestrator (disposes any already-loaded DLLs internally on failure).
                try
                {
                    createdOrch = new Il2CppVrSessionOrchestrator(
                        paths.Stereo, paths.Canvas, paths.Rig, paths.Scene, paths.Depth, paths.Audio, paths.Time);
                }
                catch
                {
                    failedSubsys = requestedMask;
                    return finalStatus = Il2CppVrBootstrapStatus.DllLoadFailed;
                }

                var initSt = createdOrch.Initialize(in initRequest, out result.InitResult, out failedSubsys);
                result.HasInitResult = true;
                if (initSt != Il2CppVrSessionStatus.Ok)
                {
                    createdOrch.Dispose();
                    if (createdOrch.IsDisposed) createdOrch = null;
                    return finalStatus = Il2CppVrBootstrapStatus.InitializeFailed;
                }

                // Commit startup atomically only if disposal was NOT requested while TryStart() ran.
                EventHandler hookToRegister = null;
                lock (bootstrapLock)
                {
                    if (!disposePending)
                    {
                        activeOrchestrator = createdOrch;
                        started = true;
                        ownerManagedThreadId = callerTid;
                        enabledSubsystems = requestedMask;
                        shippedOpenXrLoaded = openXrLoaded;
                        openXrLoaderLoaded = openXrLoader;
                        runtimeDetachCallback = options.RuntimeDetachCallback;
                        autoDetachOpenVr = options.AutoDetachOpenVr;
                        runtimeDetachInvoked = false;
                        renderBridgeDetachAttempted = false;
                        lastRuntimeDetachCode = 0;
                        if ((options.HookProcessExit || options.AutoDetachOpenVr) &&
                            (options.RuntimeDetachCallback != null || options.AutoDetachOpenVr))
                        {
                            hookToRegister = OnProcessExit;
                            processExitHandler = hookToRegister;
                        }
                        successfulStarts++;
                        lastStatus = Il2CppVrBootstrapStatus.Ok;
                        lastFailedSubsystem = Il2CppVrSubsystemMask.None;
                        createdOrch = null;
                        committed = true;
                    }
                }

                if (hookToRegister != null)
                {
                    AppDomain.CurrentDomain.ProcessExit += hookToRegister;
                }

                if (committed) return finalStatus = Il2CppVrBootstrapStatus.Ok;

                // A callback or concurrent Dispose won the race with publication.
                createdOrch.Dispose();
                if (createdOrch.IsDisposed) createdOrch = null;
                return finalStatus = Il2CppVrBootstrapStatus.Disposed;
            }
            finally
            {
                result.Status = finalStatus;
                result.FailedSubsystem = failedSubsys;
                lock (bootstrapLock)
                {
                    if (!committed)
                    {
                        lastStatus = finalStatus;
                        lastFailedSubsystem = failedSubsys;
                        failedStarts++;
                        if (createdOrch != null)
                        {
                            // Defensive custody retention if rollback/disposal could not fully unload a subsystem.
                            activeOrchestrator = createdOrch;
                            started = true;
                            ownerManagedThreadId = callerTid;
                            enabledSubsystems = requestedMask;
                            disposePending = true;
                        }
                        else if (disposePending)
                        {
                            disposed = true;
                        }
                    }
                    inLifecycleCall = false;
                    lifecycleCallThreadId = 0;
                    if (disposePending) Monitor.PulseAll(bootstrapLock);
                }
            }
        }

        public Il2CppVrBootstrapStatus Shutdown(out Il2CppVrShutdownResult shutdownResult)
        {
            shutdownResult = default;
            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppVrSessionOrchestrator orch;

            lock (bootstrapLock)
            {
                if (disposed) return Il2CppVrBootstrapStatus.Disposed;
                if (inLifecycleCall) return Il2CppVrBootstrapStatus.Busy;
                if (!started || activeOrchestrator == null)
                {
                    if (disposePending) disposed = true;
                    shutdownResult.AllSubsystemsShutdown = true;
                    lastStatus = Il2CppVrBootstrapStatus.NotStarted;
                    return Il2CppVrBootstrapStatus.NotStarted;
                }
                if (callerTid != ownerManagedThreadId) return Il2CppVrBootstrapStatus.WrongThread;
                inLifecycleCall = true;
                lifecycleCallThreadId = callerTid;
                shutdownAttempts++;
                orch = activeOrchestrator;
            }

            Il2CppVrSessionStatus shutSt = Il2CppVrSessionStatus.PartialFailure;
            bool fullyCleaned = false;
            EventHandler unhookHandler = null;
            try
            {
                shutSt = orch.Shutdown(out shutdownResult);
                if (shutSt == Il2CppVrSessionStatus.Ok && shutdownResult.AllSubsystemsShutdown)
                {
                    // All 7 IL2CPP subsystems are quiesced and zero GPU frame leases remain active.
                    // Detach the external VR runtime (e.g. ClearLastSubmittedFrame + VR_Shutdown)
                    // before unloading native libraries so compositor handles retire promptly.
                    InvokeRuntimeDetachOnce();
                    if (!orch.IsDisposed)
                    {
                        orch.Dispose();
                    }
                    fullyCleaned = orch.IsDisposed;
                }
                return fullyCleaned ? Il2CppVrBootstrapStatus.Ok : Il2CppVrBootstrapStatus.PartialShutdown;
            }
            finally
            {
                lock (bootstrapLock)
                {
                    if (fullyCleaned)
                    {
                        activeOrchestrator = null;
                        started = false;
                        ownerManagedThreadId = 0;
                        enabledSubsystems = Il2CppVrSubsystemMask.None;
                        runtimeDetachCallback = null;
                        autoDetachOpenVr = false;
                        unhookHandler = DetachProcessExitHandlerLocked();
                        lastStatus = Il2CppVrBootstrapStatus.Ok;
                        if (disposePending) disposed = true;
                    }
                    else
                    {
                        shutdownPartialFailures++;
                        lastStatus = Il2CppVrBootstrapStatus.PartialShutdown;
                    }
                    inLifecycleCall = false;
                    lifecycleCallThreadId = 0;
                    if (disposePending) Monitor.PulseAll(bootstrapLock);
                }
                if (unhookHandler != null)
                {
                    AppDomain.CurrentDomain.ProcessExit -= unhookHandler;
                }
            }
        }

        public Il2CppVrBootstrapStatus ReadDiagnostics(out Il2CppVrBootstrapDiagnostics diagnostics)
        {
            Unsafe.SkipInit(out diagnostics);
            Il2CppVrSessionOrchestrator orch;
            bool isDisposedSnap;
            bool pendingSnap;

            lock (bootstrapLock)
            {
                diagnostics.Started = started;
                diagnostics.DisposePending = disposePending;
                diagnostics.Disposed = disposed;
                diagnostics.ShippedOpenXrLoaded = shippedOpenXrLoaded;
                diagnostics.OpenXrLoaderLoaded = openXrLoaderLoaded;
                diagnostics.RuntimeDetachInvoked = runtimeDetachInvoked;
                diagnostics.RenderBridgeDetachAttempted = renderBridgeDetachAttempted;
                diagnostics.LastRuntimeDetachCode = lastRuntimeDetachCode;
                diagnostics.OwnerManagedThreadId = ownerManagedThreadId;
                diagnostics.EnabledSubsystems = enabledSubsystems;
                diagnostics.LastFailedSubsystem = lastFailedSubsystem;
                diagnostics.LastStatus = lastStatus;
                diagnostics.StartAttempts = startAttempts;
                diagnostics.SuccessfulStarts = successfulStarts;
                diagnostics.FailedStarts = failedStarts;
                diagnostics.ShutdownAttempts = shutdownAttempts;
                diagnostics.ShutdownPartialFailures = shutdownPartialFailures;
                diagnostics.RuntimeDetachFailures = runtimeDetachFailures;
                orch = activeOrchestrator;
                isDisposedSnap = disposed;
                pendingSnap = disposePending && !disposed;
            }

            if (!isDisposedSnap && orch != null)
            {
                if (orch.ReadDiagnostics(out diagnostics.SessionDiagnostics) == Il2CppVrSessionStatus.Ok)
                {
                    diagnostics.HasSessionDiagnostics = true;
                    diagnostics.RetainedNativeLibraryOnDispose =
                        pendingSnap || diagnostics.SessionDiagnostics.RetainedNativeLibraryOnDispose;
                    return Il2CppVrBootstrapStatus.Ok;
                }
                diagnostics.SessionDiagnostics = default;
            }
            else
            {
                diagnostics.SessionDiagnostics = default;
            }

            diagnostics.HasSessionDiagnostics = false;
            diagnostics.RetainedNativeLibraryOnDispose =
                pendingSnap || (orch != null && orch.RetainedNativeLibraryOnDispose);
            return Il2CppVrBootstrapStatus.Ok;
        }

        public void Dispose()
        {
            Il2CppVrSessionOrchestrator orchToDispose = null;
            int callerTid = Environment.CurrentManagedThreadId;
            bool isOwner = false;

            lock (bootstrapLock)
            {
                if (disposed) return;
                disposePending = true;

                // Same-thread reentrant Dispose() from a synchronous callback inside TryStart/Shutdown/Dispose:
                // defer without waiting so the active lifecycle call can unwind and finish cleanup without deadlocking.
                if (inLifecycleCall && lifecycleCallThreadId == callerTid)
                {
                    return;
                }

                while (inLifecycleCall)
                {
                    Monitor.Wait(bootstrapLock);
                }

                if (disposed) return;

                if (!started || activeOrchestrator == null)
                {
                    disposed = true;
                    return;
                }

                isOwner = (callerTid == ownerManagedThreadId);
                orchToDispose = activeOrchestrator;
                inLifecycleCall = true;
                lifecycleCallThreadId = callerTid;
            }

            bool finalized = false;
            EventHandler unhookHandler = null;
            try
            {
                orchToDispose.Dispose();
                finalized = isOwner && orchToDispose.IsDisposed;
                if (finalized)
                {
                    InvokeRuntimeDetachOnce();
                }
            }
            finally
            {
                lock (bootstrapLock)
                {
                    if (finalized)
                    {
                        activeOrchestrator = null;
                        started = false;
                        ownerManagedThreadId = 0;
                        enabledSubsystems = Il2CppVrSubsystemMask.None;
                        runtimeDetachCallback = null;
                        autoDetachOpenVr = false;
                        unhookHandler = DetachProcessExitHandlerLocked();
                        disposed = true;
                        lastStatus = Il2CppVrBootstrapStatus.Ok;
                    }
                    inLifecycleCall = false;
                    lifecycleCallThreadId = 0;
                    Monitor.PulseAll(bootstrapLock);
                }
                if (unhookHandler != null)
                {
                    AppDomain.CurrentDomain.ProcessExit -= unhookHandler;
                }
            }
        }
    }
}
