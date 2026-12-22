using System;
using System.IO;
using System.Runtime.CompilerServices;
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
            return opts;
        }
    }

    public struct Il2CppVrBootstrapStartResult
    {
        public Il2CppVrBootstrapStatus Status;
        public Il2CppVrSubsystemMask EnabledSubsystems;
        public Il2CppVrSubsystemMask FailedSubsystem;
        public Il2CppVrSessionInitResult InitResult;
        public bool HasInitResult;
    }

    public struct Il2CppVrBootstrapDiagnostics
    {
        public bool Started;
        public bool DisposePending;
        public bool Disposed;
        public bool RetainedNativeLibraryOnDispose;
        public int OwnerManagedThreadId;
        public Il2CppVrSubsystemMask EnabledSubsystems;
        public Il2CppVrSubsystemMask LastFailedSubsystem;
        public Il2CppVrBootstrapStatus LastStatus;
        public ulong StartAttempts;
        public ulong SuccessfulStarts;
        public ulong FailedStarts;
        public ulong ShutdownAttempts;
        public ulong ShutdownPartialFailures;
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

        public const string StereoDllFileName = "UgevrIl2CppStereoRuntime.dll";
        public const string CanvasInputDllFileName = "UgevrIl2CppCanvasInput.dll";
        public const string CameraRigDllFileName = "UgevrIl2CppCameraRig.dll";
        public const string SceneDiscoveryDllFileName = "UgevrIl2CppSceneDiscovery.dll";
        public const string DepthTextureDllFileName = "UgevrIl2CppDepthTexture.dll";
        public const string AudioListenerDllFileName = "UgevrIl2CppAudioListener.dll";
        public const string TimePhysicsDllFileName = "UgevrIl2CppTimePhysics.dll";

        readonly object bootstrapLock = new object();
        volatile Il2CppVrSessionOrchestrator activeOrchestrator;
        volatile bool started;
        volatile bool disposePending;
        volatile bool disposed;
        bool inLifecycleCall;
        int lifecycleCallThreadId;
        int ownerManagedThreadId;

        Il2CppVrSubsystemMask enabledSubsystems;
        Il2CppVrSubsystemMask lastFailedSubsystem;
        Il2CppVrBootstrapStatus lastStatus;
        ulong startAttempts;
        ulong successfulStarts;
        ulong failedStarts;
        ulong shutdownAttempts;
        ulong shutdownPartialFailures;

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

        public Il2CppVrBootstrapStatus TryStartFromEnvironment(
            string pluginDirectory,
            in Il2CppVrSessionInitRequest initRequest,
            out Il2CppVrBootstrapStartResult result)
        {
            if (!IsEnabledByEnvironment())
            {
                result = default;
                result.Status = Il2CppVrBootstrapStatus.Disabled;
                lock (bootstrapLock)
                {
                    lastStatus = Il2CppVrBootstrapStatus.Disabled;
                    lastFailedSubsystem = Il2CppVrSubsystemMask.None;
                }
                return Il2CppVrBootstrapStatus.Disabled;
            }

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
                    finalStatus = Il2CppVrBootstrapStatus.InvalidPluginDirectory;
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    result.Status = finalStatus;
                    result.FailedSubsystem = failedSubsys;
                    return finalStatus;
                }

                if (initRequest.StereoGameAssemblyModule == IntPtr.Zero)
                {
                    finalStatus = Il2CppVrBootstrapStatus.InvalidArgument;
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    result.Status = finalStatus;
                    result.FailedSubsystem = failedSubsys;
                    return finalStatus;
                }

                // Resolve and validate EVERY enabled DLL path BEFORE loading any native library.
                string stereoPath = Path.Combine(options.PluginDirectory, StereoDllFileName);
                if (!File.Exists(stereoPath))
                {
                    finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                    failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    result.Status = finalStatus;
                    result.FailedSubsystem = failedSubsys;
                    return finalStatus;
                }

                string ciPath = null;
                if (options.EnableCanvasInput)
                {
                    ciPath = Path.Combine(options.PluginDirectory, CanvasInputDllFileName);
                    if (!File.Exists(ciPath))
                    {
                        finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                        failedSubsys = Il2CppVrSubsystemMask.CanvasInput;
                        result.Status = finalStatus;
                        result.FailedSubsystem = failedSubsys;
                        return finalStatus;
                    }
                }

                string rigPath = null;
                if (options.EnableCameraRig)
                {
                    rigPath = Path.Combine(options.PluginDirectory, CameraRigDllFileName);
                    if (!File.Exists(rigPath))
                    {
                        finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                        failedSubsys = Il2CppVrSubsystemMask.CameraRig;
                        result.Status = finalStatus;
                        result.FailedSubsystem = failedSubsys;
                        return finalStatus;
                    }
                }

                string scenePath = null;
                if (options.EnableSceneDiscovery)
                {
                    scenePath = Path.Combine(options.PluginDirectory, SceneDiscoveryDllFileName);
                    if (!File.Exists(scenePath))
                    {
                        finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                        failedSubsys = Il2CppVrSubsystemMask.SceneDiscovery;
                        result.Status = finalStatus;
                        result.FailedSubsystem = failedSubsys;
                        return finalStatus;
                    }
                }

                string depthPath = null;
                if (options.EnableDepthTexture)
                {
                    depthPath = Path.Combine(options.PluginDirectory, DepthTextureDllFileName);
                    if (!File.Exists(depthPath))
                    {
                        finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                        failedSubsys = Il2CppVrSubsystemMask.DepthTexture;
                        result.Status = finalStatus;
                        result.FailedSubsystem = failedSubsys;
                        return finalStatus;
                    }
                }

                string audioPath = null;
                if (options.EnableAudioListener)
                {
                    audioPath = Path.Combine(options.PluginDirectory, AudioListenerDllFileName);
                    if (!File.Exists(audioPath))
                    {
                        finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                        failedSubsys = Il2CppVrSubsystemMask.AudioListener;
                        result.Status = finalStatus;
                        result.FailedSubsystem = failedSubsys;
                        return finalStatus;
                    }
                }

                string timePath = null;
                if (options.EnableTimePhysics)
                {
                    timePath = Path.Combine(options.PluginDirectory, TimePhysicsDllFileName);
                    if (!File.Exists(timePath))
                    {
                        finalStatus = Il2CppVrBootstrapStatus.MissingNativeDll;
                        failedSubsys = Il2CppVrSubsystemMask.TimePhysics;
                        result.Status = finalStatus;
                        result.FailedSubsystem = failedSubsys;
                        return finalStatus;
                    }
                }

                // Construct orchestrator (disposes any already-loaded DLLs internally on failure).
                try
                {
                    createdOrch = new Il2CppVrSessionOrchestrator(
                        stereoPath, ciPath, rigPath, scenePath, depthPath, audioPath, timePath);
                }
                catch
                {
                    finalStatus = Il2CppVrBootstrapStatus.DllLoadFailed;
                    failedSubsys = requestedMask;
                    result.Status = finalStatus;
                    result.FailedSubsystem = failedSubsys;
                    return finalStatus;
                }

                Il2CppVrSessionStatus initSt = createdOrch.Initialize(in initRequest, out result.InitResult);
                result.HasInitResult = true;
                if (initSt != Il2CppVrSessionStatus.Ok)
                {
                    if (result.InitResult.StereoStatus != UgevrIl2CppAbiStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.Stereo;
                    else if (options.EnableCanvasInput && result.InitResult.CanvasInputStatus != UgevrIl2CppCIStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.CanvasInput;
                    else if (options.EnableCameraRig && result.InitResult.CameraRigStatus != UgevrIl2CppRigStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.CameraRig;
                    else if (options.EnableSceneDiscovery && result.InitResult.SceneDiscoveryStatus != UgevrIl2CppSceneStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.SceneDiscovery;
                    else if (options.EnableDepthTexture && result.InitResult.DepthTextureStatus != UgevrIl2CppDepthStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.DepthTexture;
                    else if (options.EnableAudioListener && result.InitResult.AudioListenerStatus != UgevrIl2CppAudioStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.AudioListener;
                    else if (options.EnableTimePhysics && result.InitResult.TimePhysicsStatus != UgevrIl2CppTimeStatus.Ok)
                        failedSubsys = Il2CppVrSubsystemMask.TimePhysics;

                    // Transactional rollback: dispose orchestrator so all loaded native DLLs unload cleanly.
                    createdOrch.Dispose();
                    if (createdOrch.IsDisposed)
                    {
                        createdOrch = null;
                    }

                    finalStatus = Il2CppVrBootstrapStatus.InitializeFailed;
                    result.Status = finalStatus;
                    result.FailedSubsystem = failedSubsys;
                    return finalStatus;
                }

                // Commit startup atomically only if disposal was NOT requested while TryStart() ran.
                lock (bootstrapLock)
                {
                    if (!disposePending)
                    {
                        activeOrchestrator = createdOrch;
                        started = true;
                        ownerManagedThreadId = callerTid;
                        enabledSubsystems = requestedMask;
                        successfulStarts++;
                        lastStatus = Il2CppVrBootstrapStatus.Ok;
                        lastFailedSubsystem = Il2CppVrSubsystemMask.None;
                        createdOrch = null;
                        committed = true;
                    }
                }

                if (committed)
                {
                    finalStatus = Il2CppVrBootstrapStatus.Ok;
                    result.Status = Il2CppVrBootstrapStatus.Ok;
                    return Il2CppVrBootstrapStatus.Ok;
                }

                // Disposal was requested during TryStart() (either from a synchronous startup callback
                // or concurrently): resolve disposal BEFORE returning startup status so callers never
                // observe Ok with a disposed/null orchestrator.
                createdOrch.Dispose();
                if (createdOrch.IsDisposed)
                {
                    createdOrch = null;
                }

                finalStatus = Il2CppVrBootstrapStatus.Disposed;
                result.Status = finalStatus;
                result.FailedSubsystem = Il2CppVrSubsystemMask.None;
                return finalStatus;
            }
            finally
            {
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
            try
            {
                shutSt = orch.Shutdown(out shutdownResult);
                if (shutSt == Il2CppVrSessionStatus.Ok && shutdownResult.AllSubsystemsShutdown)
                {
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
                diagnostics.OwnerManagedThreadId = ownerManagedThreadId;
                diagnostics.EnabledSubsystems = enabledSubsystems;
                diagnostics.LastFailedSubsystem = lastFailedSubsystem;
                diagnostics.LastStatus = lastStatus;
                diagnostics.StartAttempts = startAttempts;
                diagnostics.SuccessfulStarts = successfulStarts;
                diagnostics.FailedStarts = failedStarts;
                diagnostics.ShutdownAttempts = shutdownAttempts;
                diagnostics.ShutdownPartialFailures = shutdownPartialFailures;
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
            try
            {
                orchToDispose.Dispose();
                finalized = isOwner && orchToDispose.IsDisposed;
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
                        disposed = true;
                        lastStatus = Il2CppVrBootstrapStatus.Ok;
                    }
                    inLifecycleCall = false;
                    lifecycleCallThreadId = 0;
                    Monitor.PulseAll(bootstrapLock);
                }
            }
        }
    }
}
