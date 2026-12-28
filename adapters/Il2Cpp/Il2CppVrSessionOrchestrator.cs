using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Subsystem = Ugevr.Il2Cpp.Il2CppVrSubsystemMask;

namespace Ugevr.Il2Cpp
{
    public enum Il2CppVrSessionStatus : int
    {
        Ok = 0,
        NotInitialized = 1,
        AlreadyInitialized = 2,
        WrongThread = 3,
        InvalidArgument = 4,
        InvalidValue = 5,
        ShuttingDown = 6,
        Busy = 7,
        SubsystemUnavailable = 8,
        InFlightLeaseActive = 9,
        PartialFailure = 10,
        SubsystemFailed = 11,
    }

    public struct Il2CppVrSessionInitRequest
    {
        public IntPtr StereoGameAssemblyModule;
        public IntPtr CanvasInputGameAssemblyModule;
        public IntPtr CameraRigGameAssemblyModule;
        public IntPtr SceneDiscoveryGameAssemblyModule;
        public IntPtr DepthTextureGameAssemblyModule;
        public IntPtr AudioListenerGameAssemblyModule;
        public IntPtr TimePhysicsGameAssemblyModule;
        public string UnityVersionOverride;
        public IntPtr StereoFallbacks;
        public IntPtr StereoUnmarshallObject;
        public IntPtr StereoMarshalObject;
        public IntPtr StereoMarshalUser;
        public ulong CameraArrayDataOffset;
        public IntPtr CanvasInputMarshalObject;
        public IntPtr CanvasInputMarshalUser;
        public UgevrIl2CppRigAbiMode CameraRigAbiOverride;
        public UgevrIl2CppDepthAbiMode DepthTextureAbiOverride;
        public IntPtr DepthTextureMarshalObject;
        public IntPtr DepthTextureMarshalUser;
        public UgevrIl2CppAudioAbiMode AudioListenerAbiOverride;
        public IntPtr AudioListenerMarshalObject;
        public IntPtr AudioListenerMarshalUser;
        public uint AudioListenerArrayDataOffset;
        public UgevrIl2CppTimeAbiMode TimePhysicsAbiOverride;
    }

    public struct Il2CppVrSessionInitResult
    {
        public Il2CppVrSessionStatus Status;
        public UgevrIl2CppAbiStatus StereoStatus;
        public UgevrIl2CppCIStatus CanvasInputStatus;
        public UgevrIl2CppRigStatus CameraRigStatus;
        public UgevrIl2CppSceneStatus SceneDiscoveryStatus;
        public UgevrIl2CppDepthStatus DepthTextureStatus;
        public UgevrIl2CppAudioStatus AudioListenerStatus;
        public UgevrIl2CppTimeStatus TimePhysicsStatus;
        public bool HasCanvasInput;
        public bool HasCameraRig;
        public bool HasSceneDiscovery;
        public bool HasDepthTexture;
        public bool HasAudioListener;
        public bool HasTimePhysics;
    }

    public struct Il2CppVrSceneTransitionResult
    {
        public Il2CppVrSessionStatus Status;
        public bool CanvasInputAttempted;
        public UgevrIl2CppCIStatus CanvasInputStatus;
        public UgevrIl2CppCIRestoreSummaryNative CanvasRestoreSummary;
        public bool CameraRigAttempted;
        public UgevrIl2CppRigStatus CameraRigStatus;
        public UgevrIl2CppRigRestoreSummaryNative RigRestoreSummary;
        public bool DepthTextureAttempted;
        public UgevrIl2CppDepthStatus DepthTextureStatus;
        public UgevrIl2CppDepthRestoreSummaryNative DepthRestoreSummary;
        public bool AudioListenerAttempted;
        public UgevrIl2CppAudioStatus AudioListenerStatus;
        public UgevrIl2CppAudioRestoreSummaryNative AudioRestoreSummary;
        public bool TimePhysicsAttempted;
        public UgevrIl2CppTimeStatus TimePhysicsStatus;
    }

    public struct Il2CppVrScenePollResult
    {
        public Il2CppVrSessionStatus Status;
        public UgevrIl2CppSceneStatus SceneStatus;
        public UgevrIl2CppSceneSnapshotNative Snapshot;
        public bool SceneChanged;
        public bool IsBaselinePoll;
        public bool TransitionTriggered;
        public Il2CppVrSceneTransitionResult TransitionResult;
    }

    public struct Il2CppVrShutdownResult
    {
        public Il2CppVrSessionStatus Status;
        public UgevrIl2CppAbiStatus StereoStatus;
        public bool HasCanvasInput;
        public UgevrIl2CppCIStatus CanvasInputStatus;
        public bool HasCameraRig;
        public UgevrIl2CppRigStatus CameraRigStatus;
        public bool HasSceneDiscovery;
        public UgevrIl2CppSceneStatus SceneDiscoveryStatus;
        public bool HasDepthTexture;
        public UgevrIl2CppDepthStatus DepthTextureStatus;
        public bool HasAudioListener;
        public UgevrIl2CppAudioStatus AudioListenerStatus;
        public bool HasTimePhysics;
        public UgevrIl2CppTimeStatus TimePhysicsStatus;
        public bool AllSubsystemsShutdown;
    }

    public struct Il2CppVrSessionDiagnostics
    {
        public bool Initialized;
        public bool Draining;
        public bool DisposePending;
        public bool Disposed;
        public bool RetainedNativeLibraryOnDispose;
        public int OwnerManagedThreadId;
        public bool HasCanvasInput;
        public bool HasCameraRig;
        public bool HasSceneDiscovery;
        public bool HasDepthTexture;
        public bool HasAudioListener;
        public bool HasTimePhysics;
        public bool StereoActive;
        public bool CanvasInputActive;
        public bool CameraRigActive;
        public bool SceneDiscoveryActive;
        public bool DepthTextureActive;
        public bool AudioListenerActive;
        public bool TimePhysicsActive;
        public ulong ActiveLeaseToken;
        public uint CurrentSceneGeneration;
        public ulong ScenePolls;
        public ulong AutoSceneTransitions;
        public ulong SceneTransitions;
        public ulong SceneTransitionFailures;
        public ulong ShutdownAttempts;
        public ulong ShutdownPartialFailures;
        public Il2CppStereoSessionDiagnostics StereoDiagnostics;
        public bool HasStereoDiagnostics;
        public Il2CppCanvasInputSessionDiagnostics CanvasInputDiagnostics;
        public bool HasCanvasInputDiagnostics;
        public Il2CppCameraRigSessionDiagnostics CameraRigDiagnostics;
        public bool HasCameraRigDiagnostics;
        public UgevrIl2CppSceneDiagnosticsNative SceneDiscoveryDiagnostics;
        public bool HasSceneDiscoveryDiagnostics;
        public UgevrIl2CppDepthDiagnosticsNative DepthTextureDiagnostics;
        public bool HasDepthTextureDiagnostics;
        public UgevrIl2CppAudioDiagnosticsNative AudioListenerDiagnostics;
        public bool HasAudioListenerDiagnostics;
        public UgevrIl2CppTimeDiagnosticsNative TimePhysicsDiagnostics;
        public bool HasTimePhysicsDiagnostics;
    }

    // Unified zero-allocation managed IL2CPP VR runtime orchestrator composing all 7 Pillar #1 -> Pillar #3 subsystems:
    //   - Il2CppStereoSessionAdapter (required: eye textures, camera discovery, SRP, stereo leases)
    //   - Il2CppCanvasInputSessionAdapter (optional: reversible UI Canvas adaptation + legacy Input)
    //   - Il2CppCameraRigSessionAdapter (optional: reversible 6DOF Transform rig mounts)
    //   - Il2CppSceneDiscoveryClient (optional: automatic Unity SceneManager transition detection)
    //   - Il2CppDepthTextureClient (optional: reversible Camera.depthTextureMode + global depth/motion textures)
    //   - Il2CppAudioListenerClient (optional: spatial-audio AudioListener discovery + reversible HMD pose sync)
    //   - Il2CppTimeAndPhysicsClient (optional: UnityEngine.Time telemetry + reversible VR fixedDeltaTime pacing)
    //
    // Provides transactional startup rollback, coordinated scene-transition restoration (manual or
    // automatic via PollSceneAndTransition), owner-thread discipline, same-thread callback Busy
    // reentrancy protection, and coordinated retryable Shutdown() / deferred Dispose() custody
    // across all configured subsystems so no GPU lease, GC handle, or native DLL is leaked.
    public sealed class Il2CppVrSessionOrchestrator : IDisposable
    {
        [ThreadStatic]
        static Il2CppVrSessionOrchestrator currentCallOrchestrator;

        readonly object orchestratorLock = new object();
        readonly Il2CppStereoSessionAdapter stereo;
        readonly Il2CppCanvasInputSessionAdapter canvasInput;
        readonly Il2CppCameraRigSessionAdapter cameraRig;
        readonly Il2CppSceneDiscoveryClient sceneDiscovery;
        readonly Il2CppDepthTextureClient depthTexture;
        readonly Il2CppAudioListenerClient audioListener;
        readonly Il2CppTimeAndPhysicsClient timePhysics;
        readonly bool ownsAdapters;

        bool draining;
        bool disposePending;
        bool disposed;
        bool inCall;
        int ownerManagedThreadId;

        readonly Subsystem configured;
        Subsystem active;

        Subsystem ConfiguredSubsystems()
        {
            var mask = Subsystem.Stereo;
            if (HasCanvasInput) mask |= Subsystem.CanvasInput;
            if (HasCameraRig) mask |= Subsystem.CameraRig;
            if (HasSceneDiscovery) mask |= Subsystem.SceneDiscovery;
            if (HasDepthTexture) mask |= Subsystem.DepthTexture;
            if (HasAudioListener) mask |= Subsystem.AudioListener;
            if (HasTimePhysics) mask |= Subsystem.TimePhysics;
            return mask;
        }

        bool hasObservedSceneBaseline;
        uint currentSceneGeneration;
        ulong scenePolls;
        ulong autoSceneTransitions;
        ulong sceneTransitions;
        ulong sceneTransitionFailures;
        ulong shutdownAttempts;
        ulong shutdownPartialFailures;

        public bool HasCanvasInput => canvasInput != null;
        public bool HasCameraRig => cameraRig != null;
        public bool HasSceneDiscovery => sceneDiscovery != null;
        public bool HasDepthTexture => depthTexture != null;
        public bool HasAudioListener => audioListener != null;
        public bool HasTimePhysics => timePhysics != null;
        public uint StereoAbiVersion => stereo.LoadedAbiVersion;
        public uint CanvasInputAbiVersion => canvasInput != null ? canvasInput.LoadedAbiVersion : 0u;
        public uint CameraRigAbiVersion => cameraRig != null ? cameraRig.LoadedAbiVersion : 0u;
        public uint SceneDiscoveryAbiVersion => sceneDiscovery != null ? sceneDiscovery.LoadedAbiVersion : 0u;
        public uint DepthTextureAbiVersion => depthTexture != null ? depthTexture.LoadedAbiVersion : 0u;
        public uint AudioListenerAbiVersion => audioListener != null ? audioListener.LoadedAbiVersion : 0u;
        public uint TimePhysicsAbiVersion => timePhysics != null ? timePhysics.LoadedAbiVersion : 0u;
        public bool IsDisposed { get { lock (orchestratorLock) return disposed; } }
        public bool IsDisposePending { get { lock (orchestratorLock) return disposePending; } }
        public bool IsDraining { get { lock (orchestratorLock) return draining; } }
        public ulong ActiveLeaseToken => stereo.ActiveLeaseToken;

        bool AnyLibraryRetained() =>
            stereo.RetainedNativeLibraryOnDispose ||
            canvasInput?.RetainedNativeLibraryOnDispose == true ||
            cameraRig?.RetainedNativeLibraryOnDispose == true ||
            sceneDiscovery?.RetainedNativeLibraryOnDispose == true ||
            depthTexture?.RetainedNativeLibraryOnDispose == true ||
            audioListener?.RetainedNativeLibraryOnDispose == true ||
            timePhysics?.RetainedNativeLibraryOnDispose == true;

        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                bool pending;
                lock (orchestratorLock) pending = disposePending && !disposed;
                return pending || AnyLibraryRetained();
            }
        }

        public Il2CppVrSessionOrchestrator(
            string stereoRuntimeDllPath,
            string canvasInputDllPath = null,
            string cameraRigDllPath = null,
            string sceneDiscoveryDllPath = null,
            string depthTextureDllPath = null,
            string audioListenerDllPath = null,
            string timePhysicsDllPath = null)
        {
            if (string.IsNullOrWhiteSpace(stereoRuntimeDllPath))
                throw new ArgumentException("Stereo runtime DLL path is required.", nameof(stereoRuntimeDllPath));

            ownsAdapters = true;
            try
            {
                stereo = new Il2CppStereoSessionAdapter(stereoRuntimeDllPath);
                if (!string.IsNullOrWhiteSpace(canvasInputDllPath))
                {
                    canvasInput = new Il2CppCanvasInputSessionAdapter(canvasInputDllPath);
                }
                if (!string.IsNullOrWhiteSpace(cameraRigDllPath))
                {
                    cameraRig = new Il2CppCameraRigSessionAdapter(cameraRigDllPath);
                }
                if (!string.IsNullOrWhiteSpace(sceneDiscoveryDllPath))
                {
                    sceneDiscovery = new Il2CppSceneDiscoveryClient(sceneDiscoveryDllPath);
                }
                if (!string.IsNullOrWhiteSpace(depthTextureDllPath))
                {
                    depthTexture = new Il2CppDepthTextureClient(depthTextureDllPath);
                }
                if (!string.IsNullOrWhiteSpace(audioListenerDllPath))
                {
                    audioListener = new Il2CppAudioListenerClient(audioListenerDllPath);
                }
                if (!string.IsNullOrWhiteSpace(timePhysicsDllPath))
                {
                    timePhysics = new Il2CppTimeAndPhysicsClient(timePhysicsDllPath);
                }
            }
            catch
            {
                DisposeOwnedAdapters();
                throw;
            }
            configured = ConfiguredSubsystems();
        }

        public Il2CppVrSessionOrchestrator(
            Il2CppStereoSessionAdapter stereoAdapter,
            Il2CppCanvasInputSessionAdapter canvasInputAdapter = null,
            Il2CppCameraRigSessionAdapter cameraRigAdapter = null,
            bool ownsAdapters = true,
            Il2CppSceneDiscoveryClient sceneDiscoveryClient = null,
            Il2CppDepthTextureClient depthTextureClient = null,
            Il2CppAudioListenerClient audioListenerClient = null,
            Il2CppTimeAndPhysicsClient timePhysicsClient = null)
        {
            stereo = stereoAdapter ?? throw new ArgumentNullException(nameof(stereoAdapter));
            canvasInput = canvasInputAdapter;
            cameraRig = cameraRigAdapter;
            sceneDiscovery = sceneDiscoveryClient;
            depthTexture = depthTextureClient;
            audioListener = audioListenerClient;
            timePhysics = timePhysicsClient;
            this.ownsAdapters = ownsAdapters;
            configured = ConfiguredSubsystems();
        }

        static Il2CppVrSessionStatus MapStereoStatus(UgevrIl2CppAbiStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppAbiStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppAbiStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppAbiStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppAbiStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppAbiStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppAbiStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppAbiStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppAbiStatus.Busy: return Il2CppVrSessionStatus.Busy;
                case UgevrIl2CppAbiStatus.InFlightLeaseActive: return Il2CppVrSessionStatus.InFlightLeaseActive;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        static Il2CppVrSessionStatus MapCanvasInputStatus(UgevrIl2CppCIStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppCIStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppCIStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppCIStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppCIStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppCIStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppCIStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppCIStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppCIStatus.Busy: return Il2CppVrSessionStatus.Busy;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        static Il2CppVrSessionStatus MapRigStatus(UgevrIl2CppRigStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppRigStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppRigStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppRigStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppRigStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppRigStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppRigStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppRigStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppRigStatus.Busy: return Il2CppVrSessionStatus.Busy;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        static Il2CppVrSessionStatus MapSceneStatus(UgevrIl2CppSceneStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppSceneStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppSceneStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppSceneStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppSceneStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppSceneStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppSceneStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppSceneStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppSceneStatus.Busy: return Il2CppVrSessionStatus.Busy;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        static Il2CppVrSessionStatus MapDepthStatus(UgevrIl2CppDepthStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppDepthStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppDepthStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppDepthStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppDepthStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppDepthStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppDepthStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppDepthStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppDepthStatus.Busy: return Il2CppVrSessionStatus.Busy;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        static Il2CppVrSessionStatus MapAudioStatus(UgevrIl2CppAudioStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppAudioStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppAudioStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppAudioStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppAudioStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppAudioStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppAudioStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppAudioStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppAudioStatus.Busy: return Il2CppVrSessionStatus.Busy;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        static Il2CppVrSessionStatus MapTimeStatus(UgevrIl2CppTimeStatus status)
        {
            switch (status)
            {
                case UgevrIl2CppTimeStatus.Ok: return Il2CppVrSessionStatus.Ok;
                case UgevrIl2CppTimeStatus.NotInitialized: return Il2CppVrSessionStatus.NotInitialized;
                case UgevrIl2CppTimeStatus.AlreadyInitialized: return Il2CppVrSessionStatus.AlreadyInitialized;
                case UgevrIl2CppTimeStatus.WrongThread: return Il2CppVrSessionStatus.WrongThread;
                case UgevrIl2CppTimeStatus.InvalidArgument: return Il2CppVrSessionStatus.InvalidArgument;
                case UgevrIl2CppTimeStatus.InvalidValue: return Il2CppVrSessionStatus.InvalidValue;
                case UgevrIl2CppTimeStatus.ShuttingDown: return Il2CppVrSessionStatus.ShuttingDown;
                case UgevrIl2CppTimeStatus.Busy: return Il2CppVrSessionStatus.Busy;
                default: return Il2CppVrSessionStatus.SubsystemFailed;
            }
        }

        void DisposeOwnedAdapters()
        {
            if (!ownsAdapters) return;
            timePhysics?.Dispose();
            audioListener?.Dispose();
            depthTexture?.Dispose();
            sceneDiscovery?.Dispose();
            cameraRig?.Dispose();
            canvasInput?.Dispose();
            stereo?.Dispose();
        }

        // A successful call owns the session until its stack scope ends. Never
        // hold the monitor across a native call, which can reenter via a callback.
        readonly ref struct OwnerCall
        {
            readonly Il2CppVrSessionOrchestrator owner;
            readonly Il2CppVrSessionOrchestrator previous;
            public readonly Il2CppVrSessionStatus Status;
            public bool Admitted => owner != null;

            public OwnerCall(Il2CppVrSessionStatus status)
            {
                owner = previous = null;
                Status = status;
            }

            public OwnerCall(Il2CppVrSessionOrchestrator owner)
            {
                this.owner = owner;
                previous = currentCallOrchestrator;
                currentCallOrchestrator = owner;
                Status = Il2CppVrSessionStatus.Ok;
            }

            public void Dispose()
            {
                if (owner == null) return;
                currentCallOrchestrator = previous;
                lock (owner.orchestratorLock) owner.FinishCall();
            }
        }

        // Called while holding orchestratorLock.
        void FinishCall()
        {
            inCall = false;
            if (disposePending) Monitor.PulseAll(orchestratorLock);
        }

        OwnerCall BeginCall(Subsystem required, bool allowWhileDraining = false)
        {
            if (ReferenceEquals(currentCallOrchestrator, this))
                return new OwnerCall(Il2CppVrSessionStatus.Busy);
            if ((configured & required) != required)
                return new OwnerCall(Il2CppVrSessionStatus.SubsystemUnavailable);

            lock (orchestratorLock)
            {
                if (disposed || active == Subsystem.None)
                    return new OwnerCall(Il2CppVrSessionStatus.NotInitialized);
                if (Environment.CurrentManagedThreadId != ownerManagedThreadId)
                    return new OwnerCall(Il2CppVrSessionStatus.WrongThread);
                if (inCall)
                    return new OwnerCall(Il2CppVrSessionStatus.Busy);
                if ((draining || disposePending) && !allowWhileDraining)
                    return new OwnerCall(Il2CppVrSessionStatus.ShuttingDown);
                if ((active & required) != required)
                    return new OwnerCall(Il2CppVrSessionStatus.NotInitialized);

                inCall = true;
                return new OwnerCall(this);
            }
        }

        public Il2CppVrSessionStatus Initialize(
            in Il2CppVrSessionInitRequest request,
            out Il2CppVrSessionInitResult result)
        {
            result = default;
            result.HasCanvasInput = canvasInput != null;
            result.HasCameraRig = cameraRig != null;
            result.HasSceneDiscovery = sceneDiscovery != null;
            result.HasDepthTexture = depthTexture != null;
            result.HasAudioListener = audioListener != null;
            result.HasTimePhysics = timePhysics != null;

            if (request.StereoGameAssemblyModule == IntPtr.Zero)
            {
                result.Status = Il2CppVrSessionStatus.InvalidArgument;
                result.StereoStatus = UgevrIl2CppAbiStatus.InvalidArgument;
                return result.Status;
            }
            if (ReferenceEquals(currentCallOrchestrator, this))
            {
                result.Status = Il2CppVrSessionStatus.Busy;
                return result.Status;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppVrSessionOrchestrator prev = currentCallOrchestrator;

            lock (orchestratorLock)
            {
                if (disposed)
                {
                    result.Status = Il2CppVrSessionStatus.NotInitialized;
                    return result.Status;
                }
                if (inCall)
                {
                    result.Status = Il2CppVrSessionStatus.Busy;
                    return result.Status;
                }
                if (draining || disposePending)
                {
                    result.Status = Il2CppVrSessionStatus.ShuttingDown;
                    return result.Status;
                }
                if (active != Subsystem.None)
                {
                    result.Status = Il2CppVrSessionStatus.AlreadyInitialized;
                    return result.Status;
                }
                inCall = true;
            }

            currentCallOrchestrator = this;
            Subsystem started = Subsystem.None;
            bool ready = false;
            try
            {
                result.Status = StartSubsystems(in request, ref result, ref started);
                ready = result.Status == Il2CppVrSessionStatus.Ok;
                if (!ready)
                {
                    // Keep the startup error in result. Any failed cleanup remains
                    // owned by this thread and can be retried through Shutdown.
                    Il2CppVrShutdownResult rollback = default;
                    StopSubsystems(ref started, ref rollback, RollbackOrder);
                }
                return result.Status;
            }
            finally
            {
                currentCallOrchestrator = prev;
                lock (orchestratorLock)
                {
                    active = started;
                    if (active != Subsystem.None)
                    {
                        draining = !ready || disposePending;
                        ownerManagedThreadId = callerTid;
                        hasObservedSceneBaseline = false;
                        currentSceneGeneration = 0u;
                    }
                    FinishCall();
                }
            }
        }

        Il2CppVrSessionStatus StartSubsystems(in Il2CppVrSessionInitRequest request,
            ref Il2CppVrSessionInitResult result, ref Subsystem started)
        {
            IntPtr fallback = request.StereoGameAssemblyModule;
            IntPtr Module(IntPtr specific) => specific != IntPtr.Zero ? specific : fallback;

            result.StereoStatus = stereo.Initialize(
                request.StereoGameAssemblyModule,
                request.UnityVersionOverride,
                request.StereoFallbacks,
                request.StereoUnmarshallObject,
                request.StereoMarshalObject,
                request.StereoMarshalUser,
                request.CameraArrayDataOffset);
            if (result.StereoStatus != UgevrIl2CppAbiStatus.Ok)
                return MapStereoStatus(result.StereoStatus);
            started |= Subsystem.Stereo;

            if (canvasInput != null)
            {
                IntPtr ciModule = Module(request.CanvasInputGameAssemblyModule);
                result.CanvasInputStatus = canvasInput.Initialize(
                    ciModule,
                    request.CanvasInputMarshalObject,
                    request.CanvasInputMarshalUser);
                if (result.CanvasInputStatus != UgevrIl2CppCIStatus.Ok)
                    return MapCanvasInputStatus(result.CanvasInputStatus);
                started |= Subsystem.CanvasInput;
            }

            if (cameraRig != null)
            {
                IntPtr rigModule = Module(request.CameraRigGameAssemblyModule);
                result.CameraRigStatus = cameraRig.Initialize(rigModule, request.CameraRigAbiOverride);
                if (result.CameraRigStatus != UgevrIl2CppRigStatus.Ok)
                    return MapRigStatus(result.CameraRigStatus);
                started |= Subsystem.CameraRig;
            }

            if (sceneDiscovery != null)
            {
                IntPtr sceneModule = Module(request.SceneDiscoveryGameAssemblyModule);
                result.SceneDiscoveryStatus = sceneDiscovery.Initialize(sceneModule);
                if (result.SceneDiscoveryStatus != UgevrIl2CppSceneStatus.Ok)
                    return MapSceneStatus(result.SceneDiscoveryStatus);
                started |= Subsystem.SceneDiscovery;
            }

            if (depthTexture != null)
            {
                IntPtr depthModule = Module(request.DepthTextureGameAssemblyModule);
                result.DepthTextureStatus = depthTexture.Initialize(
                    depthModule,
                    request.DepthTextureAbiOverride,
                    request.DepthTextureMarshalObject,
                    request.DepthTextureMarshalUser);
                if (result.DepthTextureStatus != UgevrIl2CppDepthStatus.Ok)
                    return MapDepthStatus(result.DepthTextureStatus);
                started |= Subsystem.DepthTexture;
            }

            if (audioListener != null)
            {
                IntPtr audioModule = Module(request.AudioListenerGameAssemblyModule);
                result.AudioListenerStatus = audioListener.Initialize(
                    audioModule,
                    request.AudioListenerAbiOverride,
                    request.AudioListenerMarshalObject,
                    request.AudioListenerMarshalUser,
                    request.AudioListenerArrayDataOffset);
                if (result.AudioListenerStatus != UgevrIl2CppAudioStatus.Ok)
                    return MapAudioStatus(result.AudioListenerStatus);
                started |= Subsystem.AudioListener;
            }

            if (timePhysics != null)
            {
                IntPtr timeModule = Module(request.TimePhysicsGameAssemblyModule);
                result.TimePhysicsStatus = timePhysics.Initialize(timeModule, request.TimePhysicsAbiOverride);
                if (result.TimePhysicsStatus != UgevrIl2CppTimeStatus.Ok)
                    return MapTimeStatus(result.TimePhysicsStatus);
                started |= Subsystem.TimePhysics;
            }
            return Il2CppVrSessionStatus.Ok;
        }

        // --- Stereo subsystem ---

        public Il2CppVrSessionStatus PollSrp(
            out UgevrIl2CppSrpInfoNative srpInfo,
            out bool swapped,
            out UgevrIl2CppAbiStatus stereoStatus)
        {
            using var call = BeginCall(Subsystem.Stereo, allowWhileDraining: true);
            if (!call.Admitted)
            {
                srpInfo = default;
                swapped = false;
                stereoStatus = UgevrIl2CppAbiStatus.Ok;
                return call.Status;
            }

            stereoStatus = stereo.PollSrp(out srpInfo, out swapped);
            return MapStereoStatus(stereoStatus);
        }

        public Il2CppVrSessionStatus RenderStereoFrame(
            in Il2CppStereoSessionFrameRequest request,
            out Il2CppStereoSessionFrameResult result)
        {
            using var call = BeginCall(Subsystem.Stereo);
            if (!call.Admitted)
            {
                result = default;
                return call.Status;
            }

            UgevrIl2CppAbiStatus st = stereo.RenderStereoFrame(in request, out result);
            return MapStereoStatus(st);
        }

        public Il2CppVrSessionStatus RetireFrameLease(ulong leaseToken, out UgevrIl2CppAbiStatus stereoStatus)
        {
            stereoStatus = UgevrIl2CppAbiStatus.Ok;
            if (leaseToken == 0ul)
            {
                stereoStatus = UgevrIl2CppAbiStatus.InvalidArgument;
                return Il2CppVrSessionStatus.InvalidArgument;
            }
            using var call = BeginCall(Subsystem.Stereo, allowWhileDraining: true);
            if (!call.Admitted) return call.Status;

            stereoStatus = stereo.RetireFrameLease(leaseToken);
            return MapStereoStatus(stereoStatus);
        }

        // --- Canvas & Input subsystem (optional) ---

        public Il2CppVrSessionStatus InspectCanvas(
            IntPtr canvasObject,
            out UgevrIl2CppCICanvasInfoNative info,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            using var call = BeginCall(Subsystem.CanvasInput, allowWhileDraining: true);
            if (!call.Admitted)
            {
                info = default;
                canvasStatus = UgevrIl2CppCIStatus.Ok;
                return call.Status;
            }

            canvasStatus = canvasInput.InspectCanvas(canvasObject, out info);
            return MapCanvasInputStatus(canvasStatus);
        }

        public Il2CppVrSessionStatus AdaptOverlayCanvas(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            canvasStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted) return call.Status;

            canvasStatus = canvasInput.AdaptOverlayCanvas(canvasObject, uiCameraObject, optionalPlaneDistance);
            return MapCanvasInputStatus(canvasStatus);
        }

        public Il2CppVrSessionStatus RestoreCanvas(
            IntPtr canvasObject,
            out bool skippedDestroyedCamera,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            skippedDestroyedCamera = false;
            canvasStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput, allowWhileDraining: true);
            if (!call.Admitted) return call.Status;

            canvasStatus = canvasInput.RestoreCanvas(canvasObject, out skippedDestroyedCamera);
            return MapCanvasInputStatus(canvasStatus);
        }

        public Il2CppVrSessionStatus RestoreAllCanvases(
            out UgevrIl2CppCIRestoreSummaryNative summary,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            using var call = BeginCall(Subsystem.CanvasInput, allowWhileDraining: true);
            if (!call.Admitted)
            {
                summary = default;
                canvasStatus = UgevrIl2CppCIStatus.Ok;
                return call.Status;
            }

            canvasStatus = canvasInput.RestoreAllCanvases(out summary);
            return MapCanvasInputStatus(canvasStatus);
        }

        public Il2CppVrSessionStatus GetAxisRaw(string axisName, out float value, out UgevrIl2CppCIStatus inputStatus)
        {
            value = 0.0f;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted) return call.Status;

            inputStatus = canvasInput.GetAxisRaw(axisName, out value);
            return MapCanvasInputStatus(inputStatus);
        }

        public Il2CppVrSessionStatus GetKeyInt(int keyCode, out bool pressed, out UgevrIl2CppCIStatus inputStatus)
        {
            pressed = false;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted) return call.Status;

            inputStatus = canvasInput.GetKeyInt(keyCode, out pressed);
            return MapCanvasInputStatus(inputStatus);
        }

        public Il2CppVrSessionStatus GetMouseButton(int button, out bool pressed, out UgevrIl2CppCIStatus inputStatus)
        {
            pressed = false;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted) return call.Status;

            inputStatus = canvasInput.GetMouseButton(button, out pressed);
            return MapCanvasInputStatus(inputStatus);
        }

        public Il2CppVrSessionStatus GetMousePosition(
            out UgevrIl2CppCIVec3Native position,
            out UgevrIl2CppCIStatus inputStatus)
        {
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted)
            {
                position = default;
                inputStatus = UgevrIl2CppCIStatus.Ok;
                return call.Status;
            }

            inputStatus = canvasInput.GetMousePosition(out position);
            return MapCanvasInputStatus(inputStatus);
        }

        public Il2CppVrSessionStatus ResetInputAxes(out UgevrIl2CppCIStatus inputStatus)
        {
            inputStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted) return call.Status;

            inputStatus = canvasInput.ResetInputAxes();
            return MapCanvasInputStatus(inputStatus);
        }

        public Il2CppVrSessionStatus ProbeJoystickCount(out uint count, out UgevrIl2CppCIStatus inputStatus)
        {
            count = 0u;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            using var call = BeginCall(Subsystem.CanvasInput);
            if (!call.Admitted) return call.Status;

            inputStatus = canvasInput.ProbeJoystickCount(out count);
            return MapCanvasInputStatus(inputStatus);
        }

        // --- Camera Rig 6DOF subsystem (optional) ---

        public Il2CppVrSessionStatus ReadWorldPose(
            IntPtr transformObject,
            out UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            using var call = BeginCall(Subsystem.CameraRig, allowWhileDraining: true);
            if (!call.Admitted)
            {
                pose = default;
                rigStatus = UgevrIl2CppRigStatus.Ok;
                return call.Status;
            }

            rigStatus = cameraRig.ReadWorldPose(transformObject, out pose);
            return MapRigStatus(rigStatus);
        }

        public Il2CppVrSessionStatus ReadLocalPose(
            IntPtr transformObject,
            out UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            using var call = BeginCall(Subsystem.CameraRig, allowWhileDraining: true);
            if (!call.Admitted)
            {
                pose = default;
                rigStatus = UgevrIl2CppRigStatus.Ok;
                return call.Status;
            }

            rigStatus = cameraRig.ReadLocalPose(transformObject, out pose);
            return MapRigStatus(rigStatus);
        }

        public Il2CppVrSessionStatus WriteWorldPose(
            IntPtr transformObject,
            in UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            rigStatus = UgevrIl2CppRigStatus.Ok;
            using var call = BeginCall(Subsystem.CameraRig);
            if (!call.Admitted) return call.Status;

            rigStatus = cameraRig.WriteWorldPose(transformObject, in pose);
            return MapRigStatus(rigStatus);
        }

        public Il2CppVrSessionStatus WriteLocalPose(
            IntPtr transformObject,
            in UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            rigStatus = UgevrIl2CppRigStatus.Ok;
            using var call = BeginCall(Subsystem.CameraRig);
            if (!call.Admitted) return call.Status;

            rigStatus = cameraRig.WriteLocalPose(transformObject, in pose);
            return MapRigStatus(rigStatus);
        }

        public Il2CppVrSessionStatus RestoreMount(IntPtr transformObject, out UgevrIl2CppRigStatus rigStatus)
        {
            rigStatus = UgevrIl2CppRigStatus.Ok;
            using var call = BeginCall(Subsystem.CameraRig, allowWhileDraining: true);
            if (!call.Admitted) return call.Status;

            rigStatus = cameraRig.RestoreMount(transformObject);
            return MapRigStatus(rigStatus);
        }

        public Il2CppVrSessionStatus RestoreAllMounts(
            out UgevrIl2CppRigRestoreSummaryNative summary,
            out UgevrIl2CppRigStatus rigStatus)
        {
            using var call = BeginCall(Subsystem.CameraRig, allowWhileDraining: true);
            if (!call.Admitted)
            {
                summary = default;
                rigStatus = UgevrIl2CppRigStatus.Ok;
                return call.Status;
            }

            rigStatus = cameraRig.RestoreAll(out summary);
            return MapRigStatus(rigStatus);
        }

        // --- Depth & Motion-Vector Texture subsystem (optional, Pillar #1 -> Pillar #3) ---

        public Il2CppVrSessionStatus ReadDepthTextureMode(
            IntPtr cameraObject,
            out uint modeFlags,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            using var call = BeginCall(Subsystem.DepthTexture, allowWhileDraining: true);
            if (!call.Admitted)
            {
                modeFlags = 0u;
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return call.Status;
            }

            depthStatus = depthTexture.ReadDepthTextureMode(cameraObject, out modeFlags);
            return MapDepthStatus(depthStatus);
        }

        public Il2CppVrSessionStatus ConfigureDepthTextureMode(
            IntPtr cameraObject,
            UgevrIl2CppDepthModeFlags modeFlags,
            bool replaceExisting,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            using var call = BeginCall(Subsystem.DepthTexture);
            if (!call.Admitted)
            {
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return call.Status;
            }

            depthStatus = depthTexture.ConfigureDepthTextureMode(cameraObject, modeFlags, replaceExisting);
            return MapDepthStatus(depthStatus);
        }

        public Il2CppVrSessionStatus QueryGlobalDepthTextures(
            out UgevrIl2CppDepthGlobalSnapshotNative snapshot,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            using var call = BeginCall(Subsystem.DepthTexture);
            if (!call.Admitted)
            {
                snapshot = default;
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return call.Status;
            }

            depthStatus = depthTexture.QueryGlobalTextures(out snapshot);
            return MapDepthStatus(depthStatus);
        }

        public Il2CppVrSessionStatus RestoreDepthCamera(
            IntPtr cameraObject,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            using var call = BeginCall(Subsystem.DepthTexture, allowWhileDraining: true);
            if (!call.Admitted)
            {
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return call.Status;
            }

            depthStatus = depthTexture.RestoreCamera(cameraObject);
            return MapDepthStatus(depthStatus);
        }

        public Il2CppVrSessionStatus RestoreAllDepthCameras(
            out UgevrIl2CppDepthRestoreSummaryNative summary,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            using var call = BeginCall(Subsystem.DepthTexture, allowWhileDraining: true);
            if (!call.Admitted)
            {
                summary = default;
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return call.Status;
            }

            depthStatus = depthTexture.RestoreAllCameras(out summary);
            return MapDepthStatus(depthStatus);
        }

        // --- Spatial Audio Listener subsystem (optional, Pillar #1) ---

        public Il2CppVrSessionStatus DiscoverActiveAudioListener(
            out UgevrIl2CppAudioListenerInfoNative info,
            out UgevrIl2CppAudioStatus audioStatus,
            bool forceRediscover = false)
        {
            using var call = BeginCall(Subsystem.AudioListener);
            if (!call.Admitted)
            {
                info = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.DiscoverActiveListener(out info, forceRediscover);
            return MapAudioStatus(audioStatus);
        }

        public Il2CppVrSessionStatus ReadAudioListenerPose(
            IntPtr listenerObject,
            out UgevrIl2CppAudioPoseNative pose,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            using var call = BeginCall(Subsystem.AudioListener, allowWhileDraining: true);
            if (!call.Admitted)
            {
                pose = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.ReadListenerPose(listenerObject, out pose);
            return MapAudioStatus(audioStatus);
        }

        public Il2CppVrSessionStatus SyncActiveAudioListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioListenerInfoNative syncedInfo,
            out UgevrIl2CppAudioStatus audioStatus,
            bool forceRediscover = false)
        {
            using var call = BeginCall(Subsystem.AudioListener);
            if (!call.Admitted)
            {
                syncedInfo = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.SyncActiveListenerPose(in hmdWorldPose, out syncedInfo, forceRediscover);
            return MapAudioStatus(audioStatus);
        }

        public Il2CppVrSessionStatus SyncActiveAudioListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioStatus audioStatus,
            bool forceRediscover = false)
        {
            using var call = BeginCall(Subsystem.AudioListener);
            if (!call.Admitted)
            {
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.SyncActiveListenerPose(in hmdWorldPose, forceRediscover);
            return MapAudioStatus(audioStatus);
        }

        public Il2CppVrSessionStatus SyncAudioListenerPose(
            IntPtr listenerObject,
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            using var call = BeginCall(Subsystem.AudioListener);
            if (!call.Admitted)
            {
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.SyncListenerPose(listenerObject, in hmdWorldPose);
            return MapAudioStatus(audioStatus);
        }

        public Il2CppVrSessionStatus RestoreAudioListener(
            IntPtr listenerObject,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            using var call = BeginCall(Subsystem.AudioListener, allowWhileDraining: true);
            if (!call.Admitted)
            {
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.RestoreListener(listenerObject);
            return MapAudioStatus(audioStatus);
        }

        public Il2CppVrSessionStatus RestoreAllAudioListeners(
            out UgevrIl2CppAudioRestoreSummaryNative summary,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            using var call = BeginCall(Subsystem.AudioListener, allowWhileDraining: true);
            if (!call.Admitted)
            {
                summary = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return call.Status;
            }

            audioStatus = audioListener.RestoreAllListeners(out summary);
            return MapAudioStatus(audioStatus);
        }

        // --- Time & Physics Pacing subsystem (optional, Pillar #1) ---

        public Il2CppVrSessionStatus ReadTimeTelemetry(
            out UgevrIl2CppTimeTelemetryNative telemetry,
            out UgevrIl2CppTimeStatus timeStatus)
        {
            using var call = BeginCall(Subsystem.TimePhysics, allowWhileDraining: true);
            if (!call.Admitted)
            {
                telemetry = default;
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return call.Status;
            }

            timeStatus = timePhysics.ReadTelemetry(out telemetry);
            return MapTimeStatus(timeStatus);
        }

        public Il2CppVrSessionStatus ApplyFixedDeltaTime(
            float targetSeconds,
            out UgevrIl2CppTimeStatus timeStatus)
        {
            using var call = BeginCall(Subsystem.TimePhysics);
            if (!call.Admitted)
            {
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return call.Status;
            }

            timeStatus = timePhysics.ApplyFixedDeltaTime(targetSeconds);
            return MapTimeStatus(timeStatus);
        }

        public Il2CppVrSessionStatus ApplyRefreshRateHz(
            float refreshHz,
            out UgevrIl2CppTimeStatus timeStatus)
        {
            using var call = BeginCall(Subsystem.TimePhysics);
            if (!call.Admitted)
            {
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return call.Status;
            }

            timeStatus = timePhysics.ApplyRefreshRateHz(refreshHz);
            return MapTimeStatus(timeStatus);
        }

        public Il2CppVrSessionStatus RestoreFixedDeltaTime(
            out UgevrIl2CppTimeStatus timeStatus)
        {
            using var call = BeginCall(Subsystem.TimePhysics, allowWhileDraining: true);
            if (!call.Admitted)
            {
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return call.Status;
            }

            timeStatus = timePhysics.RestoreFixedDeltaTime();
            return MapTimeStatus(timeStatus);
        }

        // --- Coordinated Scene Discovery, Transition & Shutdown ---

        bool ExecuteSceneTransitionCore(
            out Il2CppVrSceneTransitionResult result)
        {
            result = default;
            bool anyFailed = false;
            if ((active & Subsystem.CanvasInput) != 0)
            {
                result.CanvasInputAttempted = true;
                result.CanvasInputStatus = canvasInput.OnSceneTransition(out result.CanvasRestoreSummary);
                if (result.CanvasInputStatus != UgevrIl2CppCIStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if ((active & Subsystem.CameraRig) != 0)
            {
                result.CameraRigAttempted = true;
                result.CameraRigStatus = cameraRig.OnSceneTransition(out result.RigRestoreSummary);
                if (result.CameraRigStatus != UgevrIl2CppRigStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if ((active & Subsystem.DepthTexture) != 0)
            {
                result.DepthTextureAttempted = true;
                result.DepthTextureStatus = depthTexture.RestoreAllCameras(out result.DepthRestoreSummary);
                if (result.DepthTextureStatus != UgevrIl2CppDepthStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if ((active & Subsystem.AudioListener) != 0)
            {
                result.AudioListenerAttempted = true;
                result.AudioListenerStatus = audioListener.RestoreAllListeners(out result.AudioRestoreSummary);
                if (result.AudioListenerStatus != UgevrIl2CppAudioStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if ((active & Subsystem.TimePhysics) != 0)
            {
                result.TimePhysicsAttempted = true;
                result.TimePhysicsStatus = timePhysics.RestoreFixedDeltaTime();
                if (result.TimePhysicsStatus != UgevrIl2CppTimeStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            result.Status = anyFailed ? Il2CppVrSessionStatus.PartialFailure : Il2CppVrSessionStatus.Ok;
            return anyFailed;
        }

        // Polls optional Il2CppSceneDiscoveryClient and, whenever a scene transition is detected
        // (Changed != 0 or SceneGeneration advanced after baseline observation), automatically
        // drives non-short-circuiting canvas/input, camera-rig, depth-camera, audio-listener, and
        // time/physics restoration without dropping custody on partial failure. Returns
        // SubsystemUnavailable with 0 allocs when absent.
        public Il2CppVrSessionStatus PollSceneAndTransition(
            out Il2CppVrScenePollResult result,
            bool triggerTransitionOnBaseline = false)
        {
            using var call = BeginCall(Subsystem.SceneDiscovery);
            if (!call.Admitted)
            {
                result = default;
                result.Status = call.Status;
                return call.Status;
            }

            bool hadBaseline = hasObservedSceneBaseline;
            uint prevGeneration = currentSceneGeneration;
            // Skip redundant 2,664-byte managed zero-fill of result.Snapshot;
            // sceneDiscovery.PollScene(out result.Snapshot) initializes it unconditionally.
            Unsafe.SkipInit(out result);
            result.Status = Il2CppVrSessionStatus.Ok;
            result.SceneStatus = UgevrIl2CppSceneStatus.Ok;
            result.SceneChanged = false;
            result.IsBaselinePoll = false;
            result.TransitionTriggered = false;
            result.TransitionResult = default;

            bool polledOk = false;
            bool triggered = false;
            bool transitionFailed = false;
            uint observedGeneration = prevGeneration;

            try
            {
                result.SceneStatus = sceneDiscovery.PollScene(out result.Snapshot);
                if (result.SceneStatus != UgevrIl2CppSceneStatus.Ok)
                {
                    result.Status = MapSceneStatus(result.SceneStatus);
                    return result.Status;
                }

                polledOk = true;
                observedGeneration = result.Snapshot.SceneGeneration;
                bool isBaseline = !hadBaseline;
                bool changed = (result.Snapshot.Changed != 0) || (hadBaseline && observedGeneration != prevGeneration);
                result.IsBaselinePoll = isBaseline;
                result.SceneChanged = changed;

                if (changed && (!isBaseline || triggerTransitionOnBaseline))
                {
                    triggered = true;
                    result.TransitionTriggered = true;
                    transitionFailed = ExecuteSceneTransitionCore(out result.TransitionResult);
                    result.Status = transitionFailed ? Il2CppVrSessionStatus.PartialFailure : Il2CppVrSessionStatus.Ok;
                    return result.Status;
                }

                result.Status = Il2CppVrSessionStatus.Ok;
                return Il2CppVrSessionStatus.Ok;
            }
            finally
            {
                lock (orchestratorLock)
                {
                    if (polledOk)
                    {
                        scenePolls++;
                        hasObservedSceneBaseline = true;
                        currentSceneGeneration = observedGeneration;
                    }
                    if (triggered)
                    {
                        autoSceneTransitions++;
                        sceneTransitions++;
                        if (transitionFailed) sceneTransitionFailures++;
                    }
                }
            }
        }

        // Transactionally restores adapted canvases, tracked rig mounts, tracked depth cameras,
        // tracked spatial audio listeners, and VR fixedDeltaTime across a Unity scene transition.
        // Always attempts every configured active subsystem so a failure in one does not prevent
        // restoring the others, while preserving custody for retry.
        public Il2CppVrSessionStatus OnSceneTransition(out Il2CppVrSceneTransitionResult result)
        {
            using var call = BeginCall(Subsystem.None);
            if (!call.Admitted)
            {
                result = default;
                result.Status = call.Status;
                return call.Status;
            }

            bool anyFailed = false;
            try
            {
                anyFailed = ExecuteSceneTransitionCore(out result);
                return result.Status;
            }
            finally
            {
                lock (orchestratorLock)
                {
                    sceneTransitions++;
                    if (anyFailed) sceneTransitionFailures++;
                }
            }
        }

        // Startup unwinds in reverse. A live session stops scene polling
        // before restoring resources and always retires stereo last.
        static readonly Subsystem[] RollbackOrder =
        {
            Subsystem.TimePhysics, Subsystem.AudioListener, Subsystem.DepthTexture,
            Subsystem.SceneDiscovery, Subsystem.CameraRig, Subsystem.CanvasInput, Subsystem.Stereo
        };

        static readonly Subsystem[] ShutdownOrder =
        {
            Subsystem.TimePhysics, Subsystem.SceneDiscovery, Subsystem.AudioListener,
            Subsystem.DepthTexture, Subsystem.CanvasInput, Subsystem.CameraRig, Subsystem.Stereo
        };

        void StopSubsystems(ref Subsystem remaining, ref Il2CppVrShutdownResult result, Subsystem[] order)
        {
            foreach (var subsystem in order)
            {
                if ((remaining & subsystem) == 0) continue;
                bool stopped;
                switch (subsystem)
                {
                    case Subsystem.Stereo:
                        result.StereoStatus = stereo.Shutdown();
                        stopped = result.StereoStatus == UgevrIl2CppAbiStatus.Ok;
                        break;
                    case Subsystem.CanvasInput:
                        result.CanvasInputStatus = canvasInput.Shutdown();
                        stopped = result.CanvasInputStatus == UgevrIl2CppCIStatus.Ok;
                        break;
                    case Subsystem.CameraRig:
                        result.CameraRigStatus = cameraRig.Shutdown();
                        stopped = result.CameraRigStatus == UgevrIl2CppRigStatus.Ok;
                        break;
                    case Subsystem.SceneDiscovery:
                        result.SceneDiscoveryStatus = sceneDiscovery.Shutdown();
                        stopped = result.SceneDiscoveryStatus == UgevrIl2CppSceneStatus.Ok;
                        break;
                    case Subsystem.DepthTexture:
                        result.DepthTextureStatus = depthTexture.Shutdown();
                        stopped = result.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok;
                        break;
                    case Subsystem.AudioListener:
                        result.AudioListenerStatus = audioListener.Shutdown();
                        stopped = result.AudioListenerStatus == UgevrIl2CppAudioStatus.Ok;
                        break;
                    case Subsystem.TimePhysics:
                        result.TimePhysicsStatus = timePhysics.Shutdown();
                        stopped = result.TimePhysicsStatus == UgevrIl2CppTimeStatus.Ok;
                        break;
                    default:
                        throw new InvalidOperationException("Unknown session subsystem");
                }
                if (stopped) remaining &= ~subsystem;
            }
        }

        public Il2CppVrSessionStatus Shutdown(out Il2CppVrShutdownResult result)
        {
            result = default;
            result.HasCanvasInput = canvasInput != null;
            result.HasCameraRig = cameraRig != null;
            result.HasSceneDiscovery = sceneDiscovery != null;
            result.HasDepthTexture = depthTexture != null;
            result.HasAudioListener = audioListener != null;
            result.HasTimePhysics = timePhysics != null;

            if (ReferenceEquals(currentCallOrchestrator, this))
            {
                result.Status = Il2CppVrSessionStatus.Busy;
                return result.Status;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppVrSessionOrchestrator prev = currentCallOrchestrator;
            Subsystem remaining;
            bool finalizeUninitDispose = false;

            lock (orchestratorLock)
            {
                if (disposed)
                {
                    result.Status = Il2CppVrSessionStatus.NotInitialized;
                    return result.Status;
                }
                // Initialization also holds an exclusive call. It must unwind
                // before a shutdown request can release any owned adapters.
                if (active == Subsystem.None && inCall)
                {
                    result.Status = Il2CppVrSessionStatus.Busy;
                    return result.Status;
                }
                remaining = active;
                if (active == Subsystem.None)
                {
                    if (disposePending)
                    {
                        disposed = true;
                        finalizeUninitDispose = ownsAdapters;
                    }
                    result.Status = Il2CppVrSessionStatus.Ok;
                    result.AllSubsystemsShutdown = true;
                }
                else
                {
                    if (callerTid != ownerManagedThreadId)
                    {
                        result.Status = Il2CppVrSessionStatus.WrongThread;
                        return result.Status;
                    }
                    if (inCall)
                    {
                        result.Status = Il2CppVrSessionStatus.Busy;
                        return result.Status;
                    }
                    draining = true;
                    inCall = true;
                }
            }

            if (finalizeUninitDispose) DisposeOwnedAdapters();
            if (remaining == Subsystem.None) return result.Status;

            currentCallOrchestrator = this;
            bool finalizeOwnedDispose = false;
            try
            {
                StopSubsystems(ref remaining, ref result, ShutdownOrder);
                result.AllSubsystemsShutdown = remaining == Subsystem.None;
                result.Status = result.AllSubsystemsShutdown ? Il2CppVrSessionStatus.Ok : Il2CppVrSessionStatus.PartialFailure;
                return result.Status;
            }
            finally
            {
                currentCallOrchestrator = prev;
                lock (orchestratorLock)
                {
                    shutdownAttempts++;
                    active = remaining;
                    if (active == Subsystem.None)
                    {
                        draining = false;
                        ownerManagedThreadId = 0;
                        hasObservedSceneBaseline = false;
                        currentSceneGeneration = 0u;
                        if (disposePending && !disposed)
                        {
                            disposed = true;
                            finalizeOwnedDispose = ownsAdapters;
                        }
                    }
                    else
                    {
                        shutdownPartialFailures++;
                    }
                    FinishCall();
                }

                if (finalizeOwnedDispose)
                {
                    DisposeOwnedAdapters();
                }
            }
        }

        public Il2CppVrSessionStatus ReadDiagnostics(out Il2CppVrSessionDiagnostics diagnostics)
        {
            diagnostics = default;
            if (ReferenceEquals(currentCallOrchestrator, this)) return Il2CppVrSessionStatus.Busy;

            bool isDisposedSnapshot;
            bool pendingSnapshot;
            lock (orchestratorLock)
            {
                diagnostics.Initialized = active != Subsystem.None;
                diagnostics.Draining = draining;
                diagnostics.DisposePending = disposePending;
                diagnostics.Disposed = disposed;
                diagnostics.OwnerManagedThreadId = ownerManagedThreadId;
                diagnostics.HasCanvasInput = (canvasInput != null);
                diagnostics.HasCameraRig = (cameraRig != null);
                diagnostics.HasSceneDiscovery = (sceneDiscovery != null);
                diagnostics.HasDepthTexture = (depthTexture != null);
                diagnostics.HasAudioListener = (audioListener != null);
                diagnostics.HasTimePhysics = (timePhysics != null);
                diagnostics.StereoActive = (active & Subsystem.Stereo) != 0;
                diagnostics.CanvasInputActive = (active & Subsystem.CanvasInput) != 0;
                diagnostics.CameraRigActive = (active & Subsystem.CameraRig) != 0;
                diagnostics.SceneDiscoveryActive = (active & Subsystem.SceneDiscovery) != 0;
                diagnostics.DepthTextureActive = (active & Subsystem.DepthTexture) != 0;
                diagnostics.AudioListenerActive = (active & Subsystem.AudioListener) != 0;
                diagnostics.TimePhysicsActive = (active & Subsystem.TimePhysics) != 0;
                diagnostics.CurrentSceneGeneration = currentSceneGeneration;
                diagnostics.ScenePolls = scenePolls;
                diagnostics.AutoSceneTransitions = autoSceneTransitions;
                diagnostics.SceneTransitions = sceneTransitions;
                diagnostics.SceneTransitionFailures = sceneTransitionFailures;
                diagnostics.ShutdownAttempts = shutdownAttempts;
                diagnostics.ShutdownPartialFailures = shutdownPartialFailures;
                isDisposedSnapshot = disposed;
                pendingSnapshot = disposePending && !disposed;
            }

            diagnostics.ActiveLeaseToken = stereo.ActiveLeaseToken;
            diagnostics.RetainedNativeLibraryOnDispose = pendingSnapshot || AnyLibraryRetained();

            if (!isDisposedSnapshot)
            {
                diagnostics.HasStereoDiagnostics = stereo.ReadDiagnostics(out diagnostics.StereoDiagnostics) == UgevrIl2CppAbiStatus.Ok;
                if (!diagnostics.HasStereoDiagnostics) diagnostics.StereoDiagnostics = default;

                diagnostics.HasCanvasInputDiagnostics = canvasInput != null &&
                    canvasInput.ReadDiagnostics(out diagnostics.CanvasInputDiagnostics) == UgevrIl2CppCIStatus.Ok;
                if (!diagnostics.HasCanvasInputDiagnostics) diagnostics.CanvasInputDiagnostics = default;

                diagnostics.HasCameraRigDiagnostics = cameraRig != null &&
                    cameraRig.ReadDiagnostics(out diagnostics.CameraRigDiagnostics) == UgevrIl2CppRigStatus.Ok;
                if (!diagnostics.HasCameraRigDiagnostics) diagnostics.CameraRigDiagnostics = default;

                diagnostics.HasSceneDiscoveryDiagnostics = sceneDiscovery != null &&
                    sceneDiscovery.ReadDiagnostics(out diagnostics.SceneDiscoveryDiagnostics) == UgevrIl2CppSceneStatus.Ok;
                if (!diagnostics.HasSceneDiscoveryDiagnostics) diagnostics.SceneDiscoveryDiagnostics = default;

                diagnostics.HasDepthTextureDiagnostics = depthTexture != null &&
                    depthTexture.ReadDiagnostics(out diagnostics.DepthTextureDiagnostics) == UgevrIl2CppDepthStatus.Ok;
                if (!diagnostics.HasDepthTextureDiagnostics) diagnostics.DepthTextureDiagnostics = default;

                diagnostics.HasAudioListenerDiagnostics = audioListener != null &&
                    audioListener.ReadDiagnostics(out diagnostics.AudioListenerDiagnostics) == UgevrIl2CppAudioStatus.Ok;
                if (!diagnostics.HasAudioListenerDiagnostics) diagnostics.AudioListenerDiagnostics = default;

                diagnostics.HasTimePhysicsDiagnostics = timePhysics != null &&
                    timePhysics.ReadDiagnostics(out diagnostics.TimePhysicsDiagnostics) == UgevrIl2CppTimeStatus.Ok;
                if (!diagnostics.HasTimePhysicsDiagnostics) diagnostics.TimePhysicsDiagnostics = default;
            }

            return Il2CppVrSessionStatus.Ok;
        }

        public void Dispose()
        {
            bool isReentrant = ReferenceEquals(currentCallOrchestrator, this);
            int callerTid = Environment.CurrentManagedThreadId;
            bool canTryOwnerShutdown = false;
            bool finalizeImmediately = false;

            lock (orchestratorLock)
            {
                if (disposed) return;
                disposePending = true;
                draining = true;

                if (isReentrant)
                {
                    // Reentrant Dispose() from inside a native callback: quiesce future frames,
                    // adaptations, input calls, and pose writes without deadlocking, and keep
                    // RetireFrameLease/RestoreAll*/Shutdown callable once the callback unwinds.
                    return;
                }

                while (inCall)
                {
                    Monitor.Wait(orchestratorLock);
                }

                if (disposed) return;

                if (active == Subsystem.None)
                {
                    disposed = true;
                    finalizeImmediately = ownsAdapters;
                }
                else if (callerTid == ownerManagedThreadId)
                {
                    canTryOwnerShutdown = true;
                }
                // If called from a non-owner thread while initialized, leave disposePending = true
                // and all adapters alive so the owner thread can retire leases, restore canvases
                // and mounts, and call Shutdown() cleanly without losing custody.
            }

            if (canTryOwnerShutdown)
            {
                _ = Shutdown(out _);
            }
            else if (finalizeImmediately)
            {
                DisposeOwnedAdapters();
            }
        }
    }
}
