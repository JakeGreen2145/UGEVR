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
            var opts = new Il2CppVrBootstrapOptions { PluginDirectory = pluginDirectory };
            if (!IsEnvFlagEnabled(Il2CppModules.EnvEnableStereo)) return opts;
            opts.EnableStereo = true;
            opts.EnableCanvasInput = IsEnvFlagEnabled(Il2CppModules.EnvEnableCanvasInput);
            opts.EnableCameraRig = IsEnvFlagEnabled(Il2CppModules.EnvEnableCameraRig);
            opts.EnableSceneDiscovery = IsEnvFlagEnabled(Il2CppModules.EnvEnableSceneDiscovery);
            opts.EnableDepthTexture = IsEnvFlagEnabled(Il2CppModules.EnvEnableDepthTexture);
            opts.EnableAudioListener = IsEnvFlagEnabled(Il2CppModules.EnvEnableAudioListener);
            opts.EnableTimePhysics = IsEnvFlagEnabled(Il2CppModules.EnvEnableTimePhysics);
            opts.RefuseIfShippedOpenXrLoaded = IsEnvFlagEnabled(Il2CppModules.EnvRefuseShippedOpenXr);
            opts.AutoDetachOpenVr = IsEnvFlagEnabled(Il2CppModules.EnvDetachOpenVr);
            opts.HookProcessExit = opts.AutoDetachOpenVr || IsEnvFlagEnabled(Il2CppModules.EnvHookProcessExit);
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

    // Validate the entire request before loading a library. Retain ownership
    // during rollback until every GPU lease and GC handle has retired.
    public sealed class Il2CppVrRuntimeBootstrap : IDisposable
    {
        public const string EnvEnableStereo = Il2CppModules.EnvEnableStereo;
        public const string EnvEnableCanvasInput = Il2CppModules.EnvEnableCanvasInput;
        public const string EnvEnableCameraRig = Il2CppModules.EnvEnableCameraRig;
        public const string EnvEnableSceneDiscovery = Il2CppModules.EnvEnableSceneDiscovery;
        public const string EnvEnableDepthTexture = Il2CppModules.EnvEnableDepthTexture;
        public const string EnvEnableAudioListener = Il2CppModules.EnvEnableAudioListener;
        public const string EnvEnableTimePhysics = Il2CppModules.EnvEnableTimePhysics;
        public const string EnvRefuseShippedOpenXr = Il2CppModules.EnvRefuseShippedOpenXr;
        public const string EnvHookProcessExit = Il2CppModules.EnvHookProcessExit;
        public const string EnvDetachOpenVr = Il2CppModules.EnvDetachOpenVr;

        public static readonly string[] AllEnvironmentVariables = EnvironmentKeys();

        static string[] EnvironmentKeys()
        {
            var modules = Il2CppModules.Modules;
            var flags = Il2CppModules.SessionFlags;
            var keys = new string[modules.Length + flags.Length];
            for (int i = 0; i < modules.Length; ++i) keys[i] = modules[i].Flag;
            flags.CopyTo(keys, modules.Length);
            return keys;
        }

        public const string StereoDllFileName = Il2CppModules.StereoDllFileName;
        public const string CanvasInputDllFileName = Il2CppModules.CanvasInputDllFileName;
        public const string CameraRigDllFileName = Il2CppModules.CameraRigDllFileName;
        public const string SceneDiscoveryDllFileName = Il2CppModules.SceneDiscoveryDllFileName;
        public const string DepthTextureDllFileName = Il2CppModules.DepthTextureDllFileName;
        public const string AudioListenerDllFileName = Il2CppModules.AudioListenerDllFileName;
        public const string TimePhysicsDllFileName = Il2CppModules.TimePhysicsDllFileName;
        public const string RenderBridgeDllFileName = Il2CppModules.RenderBridgeDllFileName;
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
            return PreflightCore(in options, gameAssemblyModule, ModuleLoadedProbeForTest, out result, out _);
        }

        public static Il2CppVrBootstrapStatus PreflightStatic(
            in Il2CppVrBootstrapOptions options,
            IntPtr gameAssemblyModule,
            out Il2CppVrBootstrapPreflightResult result)
        {
            return PreflightCore(in options, gameAssemblyModule, null, out result, out _);
        }

        static Il2CppVrBootstrapStatus PreflightCore(
            in Il2CppVrBootstrapOptions options,
            IntPtr gameAssemblyModule,
            Func<string, bool> moduleProbe,
            out Il2CppVrBootstrapPreflightResult result,
            out (string Stereo, string Canvas, string Rig, string Scene, string Depth, string Audio, string Time) paths)
        {
            paths = default;
            result = default;
            if (!options.EnableStereo) return result.Status = Il2CppVrBootstrapStatus.Disabled;

            result.RequestedSubsystems = options.GetEnabledMask();
            result.ShippedOpenXrLoaded = IsNativeModuleLoaded("UnityOpenXR.dll", moduleProbe);
            result.OpenXrLoaderLoaded = IsNativeModuleLoaded("openxr_loader.dll", moduleProbe);
            if (string.IsNullOrWhiteSpace(options.PluginDirectory) || !Directory.Exists(options.PluginDirectory))
            {
                result.MissingSubsystemDll = Il2CppVrSubsystemMask.Stereo;
                return result.Status = Il2CppVrBootstrapStatus.InvalidPluginDirectory;
            }
            if (gameAssemblyModule == IntPtr.Zero) return result.Status = Il2CppVrBootstrapStatus.InvalidArgument;

            result.HasDomainGet = NativeLibrary.TryGetExport(gameAssemblyModule, Il2CppModules.DomainGet, out _);
            result.HasRuntimeInvoke = NativeLibrary.TryGetExport(gameAssemblyModule, Il2CppModules.RuntimeInvoke, out _);
            result.HasResolveIcall = NativeLibrary.TryGetExport(gameAssemblyModule, Il2CppModules.ResolveIcall, out _);
            result.HasObjectNew = NativeLibrary.TryGetExport(gameAssemblyModule, Il2CppModules.ObjectNew, out _);
            result.HasGcHandleNew = NativeLibrary.TryGetExport(gameAssemblyModule, Il2CppModules.GcHandleNew, out _);
            result.HasGcHandleFree = NativeLibrary.TryGetExport(gameAssemblyModule, Il2CppModules.GcHandleFree, out _);
            if (!result.AllDirectIcallCoreExportsPresent)
                return result.Status = Il2CppVrBootstrapStatus.MissingGameAssemblyExports;
            if (options.RefuseIfShippedOpenXrLoaded && (result.ShippedOpenXrLoaded || result.OpenXrLoaderLoaded))
                return result.Status = Il2CppVrBootstrapStatus.ShippedXrConflict;

            var requested = result.RequestedSubsystems;
            var directory = options.PluginDirectory;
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
            result.MissingSubsystemDll = missing;
            return result.Status = missing == Il2CppVrSubsystemMask.None
                ? Il2CppVrBootstrapStatus.Ok : Il2CppVrBootstrapStatus.MissingNativeDll;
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

            Il2CppVrSessionOrchestrator createdOrch = null;
            Il2CppVrBootstrapStatus finalStatus = Il2CppVrBootstrapStatus.InitializeFailed;
            Il2CppVrSubsystemMask failedSubsys = Il2CppVrSubsystemMask.None;
            bool committed = false;

            try
            {
                var status = PreflightCore(in options, initRequest.StereoGameAssemblyModule,
                    ModuleLoadedProbeForTest, out var admission, out var paths);
                result.EnabledSubsystems = admission.RequestedSubsystems;
                result.ShippedOpenXrLoaded = admission.ShippedOpenXrLoaded;
                result.OpenXrLoaderLoaded = admission.OpenXrLoaderLoaded;
                if (status != Il2CppVrBootstrapStatus.Ok)
                {
                    failedSubsys = admission.MissingSubsystemDll == Il2CppVrSubsystemMask.None
                        ? Il2CppVrSubsystemMask.Stereo : admission.MissingSubsystemDll;
                    return finalStatus = status;
                }

                // Construct orchestrator (disposes any already-loaded DLLs internally on failure).
                try
                {
                    createdOrch = new Il2CppVrSessionOrchestrator(
                        paths.Stereo, paths.Canvas, paths.Rig, paths.Scene, paths.Depth, paths.Audio, paths.Time);
                }
                catch
                {
                    failedSubsys = result.EnabledSubsystems;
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
                        enabledSubsystems = result.EnabledSubsystems;
                        shippedOpenXrLoaded = result.ShippedOpenXrLoaded;
                        openXrLoaderLoaded = result.OpenXrLoaderLoaded;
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
                            enabledSubsystems = result.EnabledSubsystems;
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
