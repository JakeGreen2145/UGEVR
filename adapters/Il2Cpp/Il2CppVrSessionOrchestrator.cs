using System;
using System.Runtime.CompilerServices;
using System.Threading;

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

        bool initialized;
        bool draining;
        bool disposePending;
        bool disposed;
        bool inCall;
        int ownerManagedThreadId;

        bool stereoActive;
        bool canvasInputActive;
        bool cameraRigActive;
        bool sceneDiscoveryActive;
        bool depthTextureActive;
        bool audioListenerActive;
        bool timePhysicsActive;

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

        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                bool pending;
                lock (orchestratorLock) pending = disposePending && !disposed;
                return pending
                    || stereo.RetainedNativeLibraryOnDispose
                    || (canvasInput != null && canvasInput.RetainedNativeLibraryOnDispose)
                    || (cameraRig != null && cameraRig.RetainedNativeLibraryOnDispose)
                    || (sceneDiscovery != null && sceneDiscovery.RetainedNativeLibraryOnDispose)
                    || (depthTexture != null && depthTexture.RetainedNativeLibraryOnDispose)
                    || (audioListener != null && audioListener.RetainedNativeLibraryOnDispose)
                    || (timePhysics != null && timePhysics.RetainedNativeLibraryOnDispose);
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

            Il2CppStereoSessionAdapter createdStereo = null;
            Il2CppCanvasInputSessionAdapter createdCanvasInput = null;
            Il2CppCameraRigSessionAdapter createdCameraRig = null;
            Il2CppSceneDiscoveryClient createdSceneDiscovery = null;
            Il2CppDepthTextureClient createdDepthTexture = null;
            Il2CppAudioListenerClient createdAudioListener = null;
            Il2CppTimeAndPhysicsClient createdTimePhysics = null;
            try
            {
                createdStereo = new Il2CppStereoSessionAdapter(stereoRuntimeDllPath);
                if (!string.IsNullOrWhiteSpace(canvasInputDllPath))
                {
                    createdCanvasInput = new Il2CppCanvasInputSessionAdapter(canvasInputDllPath);
                }
                if (!string.IsNullOrWhiteSpace(cameraRigDllPath))
                {
                    createdCameraRig = new Il2CppCameraRigSessionAdapter(cameraRigDllPath);
                }
                if (!string.IsNullOrWhiteSpace(sceneDiscoveryDllPath))
                {
                    createdSceneDiscovery = new Il2CppSceneDiscoveryClient(sceneDiscoveryDllPath);
                }
                if (!string.IsNullOrWhiteSpace(depthTextureDllPath))
                {
                    createdDepthTexture = new Il2CppDepthTextureClient(depthTextureDllPath);
                }
                if (!string.IsNullOrWhiteSpace(audioListenerDllPath))
                {
                    createdAudioListener = new Il2CppAudioListenerClient(audioListenerDllPath);
                }
                if (!string.IsNullOrWhiteSpace(timePhysicsDllPath))
                {
                    createdTimePhysics = new Il2CppTimeAndPhysicsClient(timePhysicsDllPath);
                }
            }
            catch
            {
                createdTimePhysics?.Dispose();
                createdAudioListener?.Dispose();
                createdDepthTexture?.Dispose();
                createdSceneDiscovery?.Dispose();
                createdCameraRig?.Dispose();
                createdCanvasInput?.Dispose();
                createdStereo?.Dispose();
                throw;
            }

            stereo = createdStereo;
            canvasInput = createdCanvasInput;
            cameraRig = createdCameraRig;
            sceneDiscovery = createdSceneDiscovery;
            depthTexture = createdDepthTexture;
            audioListener = createdAudioListener;
            timePhysics = createdTimePhysics;
            ownsAdapters = true;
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
            stereo.Dispose();
        }

        bool TryBeginOwnerCall(
            bool allowWhileDraining,
            int requiredSubsystem,
            out Il2CppVrSessionOrchestrator previousOrchestrator,
            out Il2CppVrSessionStatus rejectStatus)
        {
            // requiredSubsystem: 0 = coordinator, 1 = stereo, 2 = canvasInput, 3 = cameraRig, 4 = sceneDiscovery, 5 = depthTexture, 6 = audioListener, 7 = timePhysics
            previousOrchestrator = currentCallOrchestrator;
            if (ReferenceEquals(currentCallOrchestrator, this))
            {
                rejectStatus = Il2CppVrSessionStatus.Busy;
                return false;
            }

            if (requiredSubsystem == 2 && canvasInput == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }
            if (requiredSubsystem == 3 && cameraRig == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }
            if (requiredSubsystem == 4 && sceneDiscovery == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }
            if (requiredSubsystem == 5 && depthTexture == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }
            if (requiredSubsystem == 6 && audioListener == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }
            if (requiredSubsystem == 7 && timePhysics == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            lock (orchestratorLock)
            {
                if (disposed || !initialized)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (callerTid != ownerManagedThreadId)
                {
                    rejectStatus = Il2CppVrSessionStatus.WrongThread;
                    return false;
                }
                if (inCall)
                {
                    rejectStatus = Il2CppVrSessionStatus.Busy;
                    return false;
                }
                if ((draining || disposePending) && !allowWhileDraining)
                {
                    rejectStatus = Il2CppVrSessionStatus.ShuttingDown;
                    return false;
                }
                if (requiredSubsystem == 1 && !stereoActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (requiredSubsystem == 2 && !canvasInputActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (requiredSubsystem == 3 && !cameraRigActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (requiredSubsystem == 4 && !sceneDiscoveryActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (requiredSubsystem == 5 && !depthTextureActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (requiredSubsystem == 6 && !audioListenerActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (requiredSubsystem == 7 && !timePhysicsActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                inCall = true;
            }

            currentCallOrchestrator = this;
            rejectStatus = Il2CppVrSessionStatus.Ok;
            return true;
        }

        void EndOwnerCall(Il2CppVrSessionOrchestrator previousOrchestrator)
        {
            currentCallOrchestrator = previousOrchestrator;
            lock (orchestratorLock)
            {
                inCall = false;
                if (disposePending) Monitor.PulseAll(orchestratorLock);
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
                if (initialized)
                {
                    result.Status = Il2CppVrSessionStatus.AlreadyInitialized;
                    return result.Status;
                }
                inCall = true;
            }

            currentCallOrchestrator = this;
            bool stereoStartedHere = false;
            bool canvasInputStartedHere = false;
            bool cameraRigStartedHere = false;
            bool sceneDiscoveryStartedHere = false;
            bool depthTextureStartedHere = false;
            bool audioListenerStartedHere = false;
            bool timePhysicsStartedHere = false;
            bool allOk = false;

            try
            {
                result.StereoStatus = stereo.Initialize(
                    request.StereoGameAssemblyModule,
                    request.UnityVersionOverride,
                    request.StereoFallbacks,
                    request.StereoUnmarshallObject,
                    request.StereoMarshalObject,
                    request.StereoMarshalUser,
                    request.CameraArrayDataOffset);
                if (result.StereoStatus != UgevrIl2CppAbiStatus.Ok)
                {
                    result.Status = MapStereoStatus(result.StereoStatus);
                    return result.Status;
                }
                stereoStartedHere = true;

                if (canvasInput != null)
                {
                    IntPtr ciModule = request.CanvasInputGameAssemblyModule != IntPtr.Zero
                        ? request.CanvasInputGameAssemblyModule
                        : request.StereoGameAssemblyModule;
                    result.CanvasInputStatus = canvasInput.Initialize(
                        ciModule,
                        request.CanvasInputMarshalObject,
                        request.CanvasInputMarshalUser);
                    if (result.CanvasInputStatus != UgevrIl2CppCIStatus.Ok)
                    {
                        if (stereo.Shutdown() == UgevrIl2CppAbiStatus.Ok) stereoStartedHere = false;
                        result.Status = MapCanvasInputStatus(result.CanvasInputStatus);
                        return result.Status;
                    }
                    canvasInputStartedHere = true;
                }

                if (cameraRig != null)
                {
                    IntPtr rigModule = request.CameraRigGameAssemblyModule != IntPtr.Zero
                        ? request.CameraRigGameAssemblyModule
                        : request.StereoGameAssemblyModule;
                    result.CameraRigStatus = cameraRig.Initialize(rigModule, request.CameraRigAbiOverride);
                    if (result.CameraRigStatus != UgevrIl2CppRigStatus.Ok)
                    {
                        if (canvasInputStartedHere && canvasInput.Shutdown() == UgevrIl2CppCIStatus.Ok)
                            canvasInputStartedHere = false;
                        if (stereoStartedHere && stereo.Shutdown() == UgevrIl2CppAbiStatus.Ok)
                            stereoStartedHere = false;
                        result.Status = MapRigStatus(result.CameraRigStatus);
                        return result.Status;
                    }
                    cameraRigStartedHere = true;
                }

                if (sceneDiscovery != null)
                {
                    IntPtr sceneModule = request.SceneDiscoveryGameAssemblyModule != IntPtr.Zero
                        ? request.SceneDiscoveryGameAssemblyModule
                        : request.StereoGameAssemblyModule;
                    result.SceneDiscoveryStatus = sceneDiscovery.Initialize(sceneModule);
                    if (result.SceneDiscoveryStatus != UgevrIl2CppSceneStatus.Ok)
                    {
                        if (cameraRigStartedHere && cameraRig.Shutdown() == UgevrIl2CppRigStatus.Ok)
                            cameraRigStartedHere = false;
                        if (canvasInputStartedHere && canvasInput.Shutdown() == UgevrIl2CppCIStatus.Ok)
                            canvasInputStartedHere = false;
                        if (stereoStartedHere && stereo.Shutdown() == UgevrIl2CppAbiStatus.Ok)
                            stereoStartedHere = false;
                        result.Status = MapSceneStatus(result.SceneDiscoveryStatus);
                        return result.Status;
                    }
                    sceneDiscoveryStartedHere = true;
                }

                if (depthTexture != null)
                {
                    IntPtr depthModule = request.DepthTextureGameAssemblyModule != IntPtr.Zero
                        ? request.DepthTextureGameAssemblyModule
                        : request.StereoGameAssemblyModule;
                    result.DepthTextureStatus = depthTexture.Initialize(
                        depthModule,
                        request.DepthTextureAbiOverride,
                        request.DepthTextureMarshalObject,
                        request.DepthTextureMarshalUser);
                    if (result.DepthTextureStatus != UgevrIl2CppDepthStatus.Ok)
                    {
                        if (sceneDiscoveryStartedHere && sceneDiscovery.Shutdown() == UgevrIl2CppSceneStatus.Ok)
                            sceneDiscoveryStartedHere = false;
                        if (cameraRigStartedHere && cameraRig.Shutdown() == UgevrIl2CppRigStatus.Ok)
                            cameraRigStartedHere = false;
                        if (canvasInputStartedHere && canvasInput.Shutdown() == UgevrIl2CppCIStatus.Ok)
                            canvasInputStartedHere = false;
                        if (stereoStartedHere && stereo.Shutdown() == UgevrIl2CppAbiStatus.Ok)
                            stereoStartedHere = false;
                        result.Status = MapDepthStatus(result.DepthTextureStatus);
                        return result.Status;
                    }
                    depthTextureStartedHere = true;
                }

                if (audioListener != null)
                {
                    IntPtr audioModule = request.AudioListenerGameAssemblyModule != IntPtr.Zero
                        ? request.AudioListenerGameAssemblyModule
                        : request.StereoGameAssemblyModule;
                    result.AudioListenerStatus = audioListener.Initialize(
                        audioModule,
                        request.AudioListenerAbiOverride,
                        request.AudioListenerMarshalObject,
                        request.AudioListenerMarshalUser,
                        request.AudioListenerArrayDataOffset);
                    if (result.AudioListenerStatus != UgevrIl2CppAudioStatus.Ok)
                    {
                        if (depthTextureStartedHere && depthTexture.Shutdown() == UgevrIl2CppDepthStatus.Ok)
                            depthTextureStartedHere = false;
                        if (sceneDiscoveryStartedHere && sceneDiscovery.Shutdown() == UgevrIl2CppSceneStatus.Ok)
                            sceneDiscoveryStartedHere = false;
                        if (cameraRigStartedHere && cameraRig.Shutdown() == UgevrIl2CppRigStatus.Ok)
                            cameraRigStartedHere = false;
                        if (canvasInputStartedHere && canvasInput.Shutdown() == UgevrIl2CppCIStatus.Ok)
                            canvasInputStartedHere = false;
                        if (stereoStartedHere && stereo.Shutdown() == UgevrIl2CppAbiStatus.Ok)
                            stereoStartedHere = false;
                        result.Status = MapAudioStatus(result.AudioListenerStatus);
                        return result.Status;
                    }
                    audioListenerStartedHere = true;
                }

                if (timePhysics != null)
                {
                    IntPtr timeModule = request.TimePhysicsGameAssemblyModule != IntPtr.Zero
                        ? request.TimePhysicsGameAssemblyModule
                        : request.StereoGameAssemblyModule;
                    result.TimePhysicsStatus = timePhysics.Initialize(timeModule, request.TimePhysicsAbiOverride);
                    if (result.TimePhysicsStatus != UgevrIl2CppTimeStatus.Ok)
                    {
                        if (audioListenerStartedHere && audioListener.Shutdown() == UgevrIl2CppAudioStatus.Ok)
                            audioListenerStartedHere = false;
                        if (depthTextureStartedHere && depthTexture.Shutdown() == UgevrIl2CppDepthStatus.Ok)
                            depthTextureStartedHere = false;
                        if (sceneDiscoveryStartedHere && sceneDiscovery.Shutdown() == UgevrIl2CppSceneStatus.Ok)
                            sceneDiscoveryStartedHere = false;
                        if (cameraRigStartedHere && cameraRig.Shutdown() == UgevrIl2CppRigStatus.Ok)
                            cameraRigStartedHere = false;
                        if (canvasInputStartedHere && canvasInput.Shutdown() == UgevrIl2CppCIStatus.Ok)
                            canvasInputStartedHere = false;
                        if (stereoStartedHere && stereo.Shutdown() == UgevrIl2CppAbiStatus.Ok)
                            stereoStartedHere = false;
                        result.Status = MapTimeStatus(result.TimePhysicsStatus);
                        return result.Status;
                    }
                    timePhysicsStartedHere = true;
                }

                allOk = true;
                result.Status = Il2CppVrSessionStatus.Ok;
                return Il2CppVrSessionStatus.Ok;
            }
            finally
            {
                currentCallOrchestrator = prev;
                lock (orchestratorLock)
                {
                    if (allOk)
                    {
                        initialized = true;
                        draining = false;
                        ownerManagedThreadId = callerTid;
                        stereoActive = true;
                        canvasInputActive = (canvasInput != null);
                        cameraRigActive = (cameraRig != null);
                        sceneDiscoveryActive = (sceneDiscovery != null);
                        depthTextureActive = (depthTexture != null);
                        audioListenerActive = (audioListener != null);
                        timePhysicsActive = (timePhysics != null);
                        hasObservedSceneBaseline = false;
                        currentSceneGeneration = 0u;
                    }
                    else if (stereoStartedHere || canvasInputStartedHere || cameraRigStartedHere ||
                             sceneDiscoveryStartedHere || depthTextureStartedHere ||
                             audioListenerStartedHere || timePhysicsStartedHere)
                    {
                        // Defensive custody preservation if a rollback shutdown did not complete.
                        initialized = true;
                        draining = true;
                        ownerManagedThreadId = callerTid;
                        stereoActive = stereoStartedHere;
                        canvasInputActive = canvasInputStartedHere;
                        cameraRigActive = cameraRigStartedHere;
                        sceneDiscoveryActive = sceneDiscoveryStartedHere;
                        depthTextureActive = depthTextureStartedHere;
                        audioListenerActive = audioListenerStartedHere;
                        timePhysicsActive = timePhysicsStartedHere;
                    }
                    inCall = false;
                    if (disposePending) Monitor.PulseAll(orchestratorLock);
                }
            }
        }

        // --- Stereo subsystem ---

        public Il2CppVrSessionStatus PollSrp(
            out UgevrIl2CppSrpInfoNative srpInfo,
            out bool swapped,
            out UgevrIl2CppAbiStatus stereoStatus)
        {
            if (!TryBeginOwnerCall(true, 1, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                srpInfo = default;
                swapped = false;
                stereoStatus = UgevrIl2CppAbiStatus.Ok;
                return reject;
            }

            try
            {
                stereoStatus = stereo.PollSrp(out srpInfo, out swapped);
                return MapStereoStatus(stereoStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RenderStereoFrame(
            in Il2CppStereoSessionFrameRequest request,
            out Il2CppStereoSessionFrameResult result)
        {
            if (!TryBeginOwnerCall(false, 1, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                result = default;
                return reject;
            }

            try
            {
                UgevrIl2CppAbiStatus st = stereo.RenderStereoFrame(in request, out result);
                return MapStereoStatus(st);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RetireFrameLease(ulong leaseToken, out UgevrIl2CppAbiStatus stereoStatus)
        {
            stereoStatus = UgevrIl2CppAbiStatus.Ok;
            if (leaseToken == 0ul)
            {
                stereoStatus = UgevrIl2CppAbiStatus.InvalidArgument;
                return Il2CppVrSessionStatus.InvalidArgument;
            }
            if (!TryBeginOwnerCall(true, 1, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                stereoStatus = stereo.RetireFrameLease(leaseToken);
                return MapStereoStatus(stereoStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        // --- Canvas & Input subsystem (optional) ---

        public Il2CppVrSessionStatus InspectCanvas(
            IntPtr canvasObject,
            out UgevrIl2CppCICanvasInfoNative info,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            if (!TryBeginOwnerCall(true, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                info = default;
                canvasStatus = UgevrIl2CppCIStatus.Ok;
                return reject;
            }

            try
            {
                canvasStatus = canvasInput.InspectCanvas(canvasObject, out info);
                return MapCanvasInputStatus(canvasStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus AdaptOverlayCanvas(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            canvasStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                canvasStatus = canvasInput.AdaptOverlayCanvas(canvasObject, uiCameraObject, optionalPlaneDistance);
                return MapCanvasInputStatus(canvasStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreCanvas(
            IntPtr canvasObject,
            out bool skippedDestroyedCamera,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            skippedDestroyedCamera = false;
            canvasStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(true, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                canvasStatus = canvasInput.RestoreCanvas(canvasObject, out skippedDestroyedCamera);
                return MapCanvasInputStatus(canvasStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreAllCanvases(
            out UgevrIl2CppCIRestoreSummaryNative summary,
            out UgevrIl2CppCIStatus canvasStatus)
        {
            if (!TryBeginOwnerCall(true, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                summary = default;
                canvasStatus = UgevrIl2CppCIStatus.Ok;
                return reject;
            }

            try
            {
                canvasStatus = canvasInput.RestoreAllCanvases(out summary);
                return MapCanvasInputStatus(canvasStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus GetAxisRaw(string axisName, out float value, out UgevrIl2CppCIStatus inputStatus)
        {
            value = 0.0f;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                inputStatus = canvasInput.GetAxisRaw(axisName, out value);
                return MapCanvasInputStatus(inputStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus GetKeyInt(int keyCode, out bool pressed, out UgevrIl2CppCIStatus inputStatus)
        {
            pressed = false;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                inputStatus = canvasInput.GetKeyInt(keyCode, out pressed);
                return MapCanvasInputStatus(inputStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus GetMouseButton(int button, out bool pressed, out UgevrIl2CppCIStatus inputStatus)
        {
            pressed = false;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                inputStatus = canvasInput.GetMouseButton(button, out pressed);
                return MapCanvasInputStatus(inputStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus GetMousePosition(
            out UgevrIl2CppCIVec3Native position,
            out UgevrIl2CppCIStatus inputStatus)
        {
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                position = default;
                inputStatus = UgevrIl2CppCIStatus.Ok;
                return reject;
            }

            try
            {
                inputStatus = canvasInput.GetMousePosition(out position);
                return MapCanvasInputStatus(inputStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ResetInputAxes(out UgevrIl2CppCIStatus inputStatus)
        {
            inputStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                inputStatus = canvasInput.ResetInputAxes();
                return MapCanvasInputStatus(inputStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ProbeJoystickCount(out uint count, out UgevrIl2CppCIStatus inputStatus)
        {
            count = 0u;
            inputStatus = UgevrIl2CppCIStatus.Ok;
            if (!TryBeginOwnerCall(false, 2, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                inputStatus = canvasInput.ProbeJoystickCount(out count);
                return MapCanvasInputStatus(inputStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        // --- Camera Rig 6DOF subsystem (optional) ---

        public Il2CppVrSessionStatus ReadWorldPose(
            IntPtr transformObject,
            out UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            if (!TryBeginOwnerCall(true, 3, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                pose = default;
                rigStatus = UgevrIl2CppRigStatus.Ok;
                return reject;
            }

            try
            {
                rigStatus = cameraRig.ReadWorldPose(transformObject, out pose);
                return MapRigStatus(rigStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ReadLocalPose(
            IntPtr transformObject,
            out UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            if (!TryBeginOwnerCall(true, 3, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                pose = default;
                rigStatus = UgevrIl2CppRigStatus.Ok;
                return reject;
            }

            try
            {
                rigStatus = cameraRig.ReadLocalPose(transformObject, out pose);
                return MapRigStatus(rigStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus WriteWorldPose(
            IntPtr transformObject,
            in UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            rigStatus = UgevrIl2CppRigStatus.Ok;
            if (!TryBeginOwnerCall(false, 3, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                rigStatus = cameraRig.WriteWorldPose(transformObject, in pose);
                return MapRigStatus(rigStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus WriteLocalPose(
            IntPtr transformObject,
            in UgevrIl2CppRigPoseNative pose,
            out UgevrIl2CppRigStatus rigStatus)
        {
            rigStatus = UgevrIl2CppRigStatus.Ok;
            if (!TryBeginOwnerCall(false, 3, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                rigStatus = cameraRig.WriteLocalPose(transformObject, in pose);
                return MapRigStatus(rigStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreMount(IntPtr transformObject, out UgevrIl2CppRigStatus rigStatus)
        {
            rigStatus = UgevrIl2CppRigStatus.Ok;
            if (!TryBeginOwnerCall(true, 3, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
                return reject;

            try
            {
                rigStatus = cameraRig.RestoreMount(transformObject);
                return MapRigStatus(rigStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreAllMounts(
            out UgevrIl2CppRigRestoreSummaryNative summary,
            out UgevrIl2CppRigStatus rigStatus)
        {
            if (!TryBeginOwnerCall(true, 3, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                summary = default;
                rigStatus = UgevrIl2CppRigStatus.Ok;
                return reject;
            }

            try
            {
                rigStatus = cameraRig.RestoreAll(out summary);
                return MapRigStatus(rigStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        // --- Depth & Motion-Vector Texture subsystem (optional, Pillar #1 -> Pillar #3) ---

        public Il2CppVrSessionStatus ReadDepthTextureMode(
            IntPtr cameraObject,
            out uint modeFlags,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            if (!TryBeginOwnerCall(true, 5, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                modeFlags = 0u;
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return reject;
            }

            try
            {
                depthStatus = depthTexture.ReadDepthTextureMode(cameraObject, out modeFlags);
                return MapDepthStatus(depthStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ConfigureDepthTextureMode(
            IntPtr cameraObject,
            UgevrIl2CppDepthModeFlags modeFlags,
            bool replaceExisting,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            if (!TryBeginOwnerCall(false, 5, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return reject;
            }

            try
            {
                depthStatus = depthTexture.ConfigureDepthTextureMode(cameraObject, modeFlags, replaceExisting);
                return MapDepthStatus(depthStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus QueryGlobalDepthTextures(
            out UgevrIl2CppDepthGlobalSnapshotNative snapshot,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            if (!TryBeginOwnerCall(false, 5, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                snapshot = default;
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return reject;
            }

            try
            {
                depthStatus = depthTexture.QueryGlobalTextures(out snapshot);
                return MapDepthStatus(depthStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreDepthCamera(
            IntPtr cameraObject,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            if (!TryBeginOwnerCall(true, 5, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return reject;
            }

            try
            {
                depthStatus = depthTexture.RestoreCamera(cameraObject);
                return MapDepthStatus(depthStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreAllDepthCameras(
            out UgevrIl2CppDepthRestoreSummaryNative summary,
            out UgevrIl2CppDepthStatus depthStatus)
        {
            if (!TryBeginOwnerCall(true, 5, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                summary = default;
                depthStatus = UgevrIl2CppDepthStatus.Ok;
                return reject;
            }

            try
            {
                depthStatus = depthTexture.RestoreAllCameras(out summary);
                return MapDepthStatus(depthStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        // --- Spatial Audio Listener subsystem (optional, Pillar #1) ---

        public Il2CppVrSessionStatus DiscoverActiveAudioListener(
            out UgevrIl2CppAudioListenerInfoNative info,
            out UgevrIl2CppAudioStatus audioStatus,
            bool forceRediscover = false)
        {
            if (!TryBeginOwnerCall(false, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                info = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.DiscoverActiveListener(out info, forceRediscover);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ReadAudioListenerPose(
            IntPtr listenerObject,
            out UgevrIl2CppAudioPoseNative pose,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            if (!TryBeginOwnerCall(true, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                pose = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.ReadListenerPose(listenerObject, out pose);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus SyncActiveAudioListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioListenerInfoNative syncedInfo,
            out UgevrIl2CppAudioStatus audioStatus,
            bool forceRediscover = false)
        {
            if (!TryBeginOwnerCall(false, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                syncedInfo = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.SyncActiveListenerPose(in hmdWorldPose, out syncedInfo, forceRediscover);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus SyncActiveAudioListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioStatus audioStatus,
            bool forceRediscover = false)
        {
            if (!TryBeginOwnerCall(false, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.SyncActiveListenerPose(in hmdWorldPose, forceRediscover);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus SyncAudioListenerPose(
            IntPtr listenerObject,
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            if (!TryBeginOwnerCall(false, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.SyncListenerPose(listenerObject, in hmdWorldPose);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreAudioListener(
            IntPtr listenerObject,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            if (!TryBeginOwnerCall(true, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.RestoreListener(listenerObject);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreAllAudioListeners(
            out UgevrIl2CppAudioRestoreSummaryNative summary,
            out UgevrIl2CppAudioStatus audioStatus)
        {
            if (!TryBeginOwnerCall(true, 6, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                summary = default;
                audioStatus = UgevrIl2CppAudioStatus.Ok;
                return reject;
            }

            try
            {
                audioStatus = audioListener.RestoreAllListeners(out summary);
                return MapAudioStatus(audioStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        // --- Time & Physics Pacing subsystem (optional, Pillar #1) ---

        public Il2CppVrSessionStatus ReadTimeTelemetry(
            out UgevrIl2CppTimeTelemetryNative telemetry,
            out UgevrIl2CppTimeStatus timeStatus)
        {
            if (!TryBeginOwnerCall(true, 7, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                telemetry = default;
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return reject;
            }

            try
            {
                timeStatus = timePhysics.ReadTelemetry(out telemetry);
                return MapTimeStatus(timeStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ApplyFixedDeltaTime(
            float targetSeconds,
            out UgevrIl2CppTimeStatus timeStatus)
        {
            if (!TryBeginOwnerCall(false, 7, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return reject;
            }

            try
            {
                timeStatus = timePhysics.ApplyFixedDeltaTime(targetSeconds);
                return MapTimeStatus(timeStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus ApplyRefreshRateHz(
            float refreshHz,
            out UgevrIl2CppTimeStatus timeStatus)
        {
            if (!TryBeginOwnerCall(false, 7, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return reject;
            }

            try
            {
                timeStatus = timePhysics.ApplyRefreshRateHz(refreshHz);
                return MapTimeStatus(timeStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        public Il2CppVrSessionStatus RestoreFixedDeltaTime(
            out UgevrIl2CppTimeStatus timeStatus)
        {
            if (!TryBeginOwnerCall(true, 7, out Il2CppVrSessionOrchestrator prev, out Il2CppVrSessionStatus reject))
            {
                timeStatus = UgevrIl2CppTimeStatus.Ok;
                return reject;
            }

            try
            {
                timeStatus = timePhysics.RestoreFixedDeltaTime();
                return MapTimeStatus(timeStatus);
            }
            finally
            {
                EndOwnerCall(prev);
            }
        }

        // --- Coordinated Scene Discovery, Transition & Shutdown ---

        bool ExecuteSceneTransitionCore(
            bool runCanvas,
            bool runRig,
            bool runDepth,
            bool runAudio,
            bool runTimePhysics,
            out Il2CppVrSceneTransitionResult result)
        {
            result = default;
            bool anyFailed = false;
            if (runCanvas)
            {
                result.CanvasInputAttempted = true;
                result.CanvasInputStatus = canvasInput.OnSceneTransition(out result.CanvasRestoreSummary);
                if (result.CanvasInputStatus != UgevrIl2CppCIStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if (runRig)
            {
                result.CameraRigAttempted = true;
                result.CameraRigStatus = cameraRig.OnSceneTransition(out result.RigRestoreSummary);
                if (result.CameraRigStatus != UgevrIl2CppRigStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if (runDepth)
            {
                result.DepthTextureAttempted = true;
                result.DepthTextureStatus = depthTexture.RestoreAllCameras(out result.DepthRestoreSummary);
                if (result.DepthTextureStatus != UgevrIl2CppDepthStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if (runAudio)
            {
                result.AudioListenerAttempted = true;
                result.AudioListenerStatus = audioListener.RestoreAllListeners(out result.AudioRestoreSummary);
                if (result.AudioListenerStatus != UgevrIl2CppAudioStatus.Ok)
                {
                    anyFailed = true;
                }
            }

            if (runTimePhysics)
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
        bool TryBeginScenePollCall(
            out Il2CppVrSessionOrchestrator previousOrchestrator,
            out Il2CppVrSessionStatus rejectStatus,
            out bool runCanvas,
            out bool runRig,
            out bool runDepth,
            out bool runAudio,
            out bool runTimePhysics,
            out bool hadBaseline,
            out uint prevGeneration)
        {
            previousOrchestrator = currentCallOrchestrator;
            runCanvas = false;
            runRig = false;
            runDepth = false;
            runAudio = false;
            runTimePhysics = false;
            hadBaseline = false;
            prevGeneration = 0u;
            if (ReferenceEquals(currentCallOrchestrator, this))
            {
                rejectStatus = Il2CppVrSessionStatus.Busy;
                return false;
            }
            if (sceneDiscovery == null)
            {
                rejectStatus = Il2CppVrSessionStatus.SubsystemUnavailable;
                return false;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            lock (orchestratorLock)
            {
                if (disposed || !initialized)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (callerTid != ownerManagedThreadId)
                {
                    rejectStatus = Il2CppVrSessionStatus.WrongThread;
                    return false;
                }
                if (inCall)
                {
                    rejectStatus = Il2CppVrSessionStatus.Busy;
                    return false;
                }
                if (draining || disposePending)
                {
                    rejectStatus = Il2CppVrSessionStatus.ShuttingDown;
                    return false;
                }
                if (!sceneDiscoveryActive)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                inCall = true;
                runCanvas = (canvasInput != null) && canvasInputActive;
                runRig = (cameraRig != null) && cameraRigActive;
                runDepth = (depthTexture != null) && depthTextureActive;
                runAudio = (audioListener != null) && audioListenerActive;
                runTimePhysics = (timePhysics != null) && timePhysicsActive;
                hadBaseline = hasObservedSceneBaseline;
                prevGeneration = currentSceneGeneration;
            }

            currentCallOrchestrator = this;
            rejectStatus = Il2CppVrSessionStatus.Ok;
            return true;
        }

        public Il2CppVrSessionStatus PollSceneAndTransition(
            out Il2CppVrScenePollResult result,
            bool triggerTransitionOnBaseline = false)
        {
            if (!TryBeginScenePollCall(
                    out Il2CppVrSessionOrchestrator prev,
                    out Il2CppVrSessionStatus reject,
                    out bool runCanvas,
                    out bool runRig,
                    out bool runDepth,
                    out bool runAudio,
                    out bool runTimePhysics,
                    out bool hadBaseline,
                    out uint prevGeneration))
            {
                result = default;
                result.Status = reject;
                return reject;
            }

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
                    transitionFailed = ExecuteSceneTransitionCore(runCanvas, runRig, runDepth, runAudio, runTimePhysics, out result.TransitionResult);
                    result.Status = transitionFailed ? Il2CppVrSessionStatus.PartialFailure : Il2CppVrSessionStatus.Ok;
                    return result.Status;
                }

                result.Status = Il2CppVrSessionStatus.Ok;
                return Il2CppVrSessionStatus.Ok;
            }
            finally
            {
                currentCallOrchestrator = prev;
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
                    inCall = false;
                    if (disposePending) Monitor.PulseAll(orchestratorLock);
                }
            }
        }

        bool TryBeginSceneTransitionCall(
            out Il2CppVrSessionOrchestrator previousOrchestrator,
            out Il2CppVrSessionStatus rejectStatus,
            out bool runCanvas,
            out bool runRig,
            out bool runDepth,
            out bool runAudio,
            out bool runTimePhysics)
        {
            previousOrchestrator = currentCallOrchestrator;
            runCanvas = false;
            runRig = false;
            runDepth = false;
            runAudio = false;
            runTimePhysics = false;
            if (ReferenceEquals(currentCallOrchestrator, this))
            {
                rejectStatus = Il2CppVrSessionStatus.Busy;
                return false;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            lock (orchestratorLock)
            {
                if (disposed || !initialized)
                {
                    rejectStatus = Il2CppVrSessionStatus.NotInitialized;
                    return false;
                }
                if (callerTid != ownerManagedThreadId)
                {
                    rejectStatus = Il2CppVrSessionStatus.WrongThread;
                    return false;
                }
                if (inCall)
                {
                    rejectStatus = Il2CppVrSessionStatus.Busy;
                    return false;
                }
                if (draining || disposePending)
                {
                    rejectStatus = Il2CppVrSessionStatus.ShuttingDown;
                    return false;
                }
                inCall = true;
                runCanvas = (canvasInput != null) && canvasInputActive;
                runRig = (cameraRig != null) && cameraRigActive;
                runDepth = (depthTexture != null) && depthTextureActive;
                runAudio = (audioListener != null) && audioListenerActive;
                runTimePhysics = (timePhysics != null) && timePhysicsActive;
            }

            currentCallOrchestrator = this;
            rejectStatus = Il2CppVrSessionStatus.Ok;
            return true;
        }

        // Transactionally restores adapted canvases, tracked rig mounts, tracked depth cameras,
        // tracked spatial audio listeners, and VR fixedDeltaTime across a Unity scene transition.
        // Always attempts every configured active subsystem so a failure in one does not prevent
        // restoring the others, while preserving custody for retry.
        public Il2CppVrSessionStatus OnSceneTransition(out Il2CppVrSceneTransitionResult result)
        {
            if (!TryBeginSceneTransitionCall(
                    out Il2CppVrSessionOrchestrator prev,
                    out Il2CppVrSessionStatus reject,
                    out bool runCanvas,
                    out bool runRig,
                    out bool runDepth,
                    out bool runAudio,
                    out bool runTimePhysics))
            {
                result = default;
                result.Status = reject;
                return reject;
            }

            bool anyFailed = false;
            try
            {
                anyFailed = ExecuteSceneTransitionCore(runCanvas, runRig, runDepth, runAudio, runTimePhysics, out result);
                return result.Status;
            }
            finally
            {
                currentCallOrchestrator = prev;
                lock (orchestratorLock)
                {
                    sceneTransitions++;
                    if (anyFailed) sceneTransitionFailures++;
                    inCall = false;
                    if (disposePending) Monitor.PulseAll(orchestratorLock);
                }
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
            bool shutStereo;
            bool shutCanvas;
            bool shutRig;
            bool shutScene;
            bool shutDepth;
            bool shutAudio;
            bool shutTime;
            bool finalizeUninitDispose = false;

            lock (orchestratorLock)
            {
                if (disposed)
                {
                    result.Status = Il2CppVrSessionStatus.NotInitialized;
                    return result.Status;
                }
                if (!initialized)
                {
                    if (disposePending)
                    {
                        disposed = true;
                        finalizeUninitDispose = ownsAdapters;
                    }
                    result.Status = Il2CppVrSessionStatus.Ok;
                    result.AllSubsystemsShutdown = true;
                    // Fall through outside lock to dispose owned adapters if pending.
                    shutStereo = false;
                    shutCanvas = false;
                    shutRig = false;
                    shutScene = false;
                    shutDepth = false;
                    shutAudio = false;
                    shutTime = false;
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
                    shutStereo = stereoActive;
                    shutCanvas = (canvasInput != null) && canvasInputActive;
                    shutRig = (cameraRig != null) && cameraRigActive;
                    shutScene = (sceneDiscovery != null) && sceneDiscoveryActive;
                    shutDepth = (depthTexture != null) && depthTextureActive;
                    shutAudio = (audioListener != null) && audioListenerActive;
                    shutTime = (timePhysics != null) && timePhysicsActive;
                }
            }

            if (finalizeUninitDispose)
            {
                DisposeOwnedAdapters();
                return Il2CppVrSessionStatus.Ok;
            }
            if (!shutStereo && !shutCanvas && !shutRig && !shutScene && !shutDepth && !shutAudio && !shutTime)
            {
                return Il2CppVrSessionStatus.Ok;
            }

            currentCallOrchestrator = this;
            bool stereoOk = !shutStereo;
            bool canvasOk = !shutCanvas;
            bool rigOk = !shutRig;
            bool sceneOk = !shutScene;
            bool depthOk = !shutDepth;
            bool audioOk = !shutAudio;
            bool timeOk = !shutTime;
            bool finalizeOwnedDispose = false;

            try
            {
                // Always attempt every remaining active subsystem so an active GPU lease or
                // rejected restore in one subsystem still quiesces and shuts down the others.
                if (shutTime)
                {
                    result.TimePhysicsStatus = timePhysics.Shutdown();
                    timeOk = (result.TimePhysicsStatus == UgevrIl2CppTimeStatus.Ok);
                }

                if (shutScene)
                {
                    result.SceneDiscoveryStatus = sceneDiscovery.Shutdown();
                    sceneOk = (result.SceneDiscoveryStatus == UgevrIl2CppSceneStatus.Ok);
                }

                if (shutAudio)
                {
                    result.AudioListenerStatus = audioListener.Shutdown();
                    audioOk = (result.AudioListenerStatus == UgevrIl2CppAudioStatus.Ok);
                }

                if (shutDepth)
                {
                    result.DepthTextureStatus = depthTexture.Shutdown();
                    depthOk = (result.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok);
                }

                if (shutCanvas)
                {
                    result.CanvasInputStatus = canvasInput.Shutdown();
                    canvasOk = (result.CanvasInputStatus == UgevrIl2CppCIStatus.Ok);
                }

                if (shutRig)
                {
                    result.CameraRigStatus = cameraRig.Shutdown();
                    rigOk = (result.CameraRigStatus == UgevrIl2CppRigStatus.Ok);
                }

                if (shutStereo)
                {
                    result.StereoStatus = stereo.Shutdown();
                    stereoOk = (result.StereoStatus == UgevrIl2CppAbiStatus.Ok);
                }

                bool allDone = stereoOk && canvasOk && rigOk && sceneOk && depthOk && audioOk && timeOk;
                result.AllSubsystemsShutdown = allDone;
                result.Status = allDone ? Il2CppVrSessionStatus.Ok : Il2CppVrSessionStatus.PartialFailure;
                return result.Status;
            }
            finally
            {
                currentCallOrchestrator = prev;
                lock (orchestratorLock)
                {
                    shutdownAttempts++;
                    if (shutStereo && stereoOk) stereoActive = false;
                    if (shutCanvas && canvasOk) canvasInputActive = false;
                    if (shutRig && rigOk) cameraRigActive = false;
                    if (shutScene && sceneOk) sceneDiscoveryActive = false;
                    if (shutDepth && depthOk) depthTextureActive = false;
                    if (shutAudio && audioOk) audioListenerActive = false;
                    if (shutTime && timeOk) timePhysicsActive = false;

                    bool allDone = !stereoActive && !canvasInputActive && !cameraRigActive &&
                                   !sceneDiscoveryActive && !depthTextureActive && !audioListenerActive && !timePhysicsActive;
                    if (allDone)
                    {
                        initialized = false;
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
                    inCall = false;
                    if (disposePending) Monitor.PulseAll(orchestratorLock);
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
                diagnostics.Initialized = initialized;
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
                diagnostics.StereoActive = stereoActive;
                diagnostics.CanvasInputActive = canvasInputActive;
                diagnostics.CameraRigActive = cameraRigActive;
                diagnostics.SceneDiscoveryActive = sceneDiscoveryActive;
                diagnostics.DepthTextureActive = depthTextureActive;
                diagnostics.AudioListenerActive = audioListenerActive;
                diagnostics.TimePhysicsActive = timePhysicsActive;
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
            diagnostics.RetainedNativeLibraryOnDispose =
                pendingSnapshot
                || stereo.RetainedNativeLibraryOnDispose
                || (canvasInput != null && canvasInput.RetainedNativeLibraryOnDispose)
                || (cameraRig != null && cameraRig.RetainedNativeLibraryOnDispose)
                || (sceneDiscovery != null && sceneDiscovery.RetainedNativeLibraryOnDispose)
                || (depthTexture != null && depthTexture.RetainedNativeLibraryOnDispose)
                || (audioListener != null && audioListener.RetainedNativeLibraryOnDispose)
                || (timePhysics != null && timePhysics.RetainedNativeLibraryOnDispose);

            if (!isDisposedSnapshot)
            {
                if (stereo.ReadDiagnostics(out diagnostics.StereoDiagnostics) == UgevrIl2CppAbiStatus.Ok)
                {
                    diagnostics.HasStereoDiagnostics = true;
                }
                else
                {
                    diagnostics.StereoDiagnostics = default;
                }

                if (canvasInput != null)
                {
                    if (canvasInput.ReadDiagnostics(out diagnostics.CanvasInputDiagnostics) == UgevrIl2CppCIStatus.Ok)
                    {
                        diagnostics.HasCanvasInputDiagnostics = true;
                    }
                    else
                    {
                        diagnostics.CanvasInputDiagnostics = default;
                    }
                }

                if (cameraRig != null)
                {
                    if (cameraRig.ReadDiagnostics(out diagnostics.CameraRigDiagnostics) == UgevrIl2CppRigStatus.Ok)
                    {
                        diagnostics.HasCameraRigDiagnostics = true;
                    }
                    else
                    {
                        diagnostics.CameraRigDiagnostics = default;
                    }
                }

                if (sceneDiscovery != null)
                {
                    if (sceneDiscovery.ReadDiagnostics(out diagnostics.SceneDiscoveryDiagnostics) == UgevrIl2CppSceneStatus.Ok)
                    {
                        diagnostics.HasSceneDiscoveryDiagnostics = true;
                    }
                    else
                    {
                        diagnostics.SceneDiscoveryDiagnostics = default;
                    }
                }

                if (depthTexture != null)
                {
                    if (depthTexture.ReadDiagnostics(out diagnostics.DepthTextureDiagnostics) == UgevrIl2CppDepthStatus.Ok)
                    {
                        diagnostics.HasDepthTextureDiagnostics = true;
                    }
                    else
                    {
                        diagnostics.DepthTextureDiagnostics = default;
                    }
                }

                if (audioListener != null)
                {
                    if (audioListener.ReadDiagnostics(out diagnostics.AudioListenerDiagnostics) == UgevrIl2CppAudioStatus.Ok)
                    {
                        diagnostics.HasAudioListenerDiagnostics = true;
                    }
                    else
                    {
                        diagnostics.AudioListenerDiagnostics = default;
                    }
                }

                if (timePhysics != null)
                {
                    if (timePhysics.ReadDiagnostics(out diagnostics.TimePhysicsDiagnostics) == UgevrIl2CppTimeStatus.Ok)
                    {
                        diagnostics.HasTimePhysicsDiagnostics = true;
                    }
                    else
                    {
                        diagnostics.TimePhysicsDiagnostics = default;
                    }
                }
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

                if (!initialized)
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
