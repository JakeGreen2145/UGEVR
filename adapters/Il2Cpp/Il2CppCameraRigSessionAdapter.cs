using System;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public struct Il2CppCameraRigSessionDiagnostics
    {
        public bool Initialized;
        public bool Draining;
        public bool DisposePending;
        public bool Disposed;
        public bool RetainedNativeLibraryOnDispose;
        public int OwnerManagedThreadId;
        public uint TrackedMountCount;
        public ulong PoseReads;
        public ulong PoseWrites;
        public ulong MountRestorations;
        public ulong SceneTransitionRestores;
        public ulong RestoreFailures;
        public UgevrIl2CppRigDiagnosticsNative NativeDiagnostics;
        public bool HasNativeDiagnostics;
    }

    // High-level zero-allocation managed 6DOF camera/hand/weapon rig session adapter composing
    // Il2CppCameraRigClient. Provides reversible world/local pose updates with finite/unit-quaternion
    // validation, transactional scene-transition restoration, owner-thread enforcement,
    // same-thread callback Busy reentrancy protection, and deferred Dispose() custody.
    public sealed class Il2CppCameraRigSessionAdapter : IDisposable
    {
        const float UnitQuatNormSqTolerance = 0.004f;

        [ThreadStatic]
        static Il2CppCameraRigSessionAdapter currentCallSession;

        readonly object sessionLock = new object();
        readonly Il2CppCameraRigClient client;
        readonly bool ownsClient;

        bool initialized;
        bool draining;
        bool disposePending;
        bool disposed;
        bool inNativeCall;
        int ownerManagedThreadId;

        ulong poseReads;
        ulong poseWrites;
        ulong mountRestorations;
        ulong sceneTransitionRestores;
        ulong restoreFailures;

        public uint LoadedAbiVersion => client.LoadedAbiVersion;
        public bool IsDisposed { get { lock (sessionLock) return disposed; } }
        public bool IsDisposePending { get { lock (sessionLock) return disposePending; } }
        public bool IsDraining { get { lock (sessionLock) return draining; } }
        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                bool pending;
                lock (sessionLock) pending = disposePending && !disposed;
                return pending || client.RetainedNativeLibraryOnDispose;
            }
        }

        public Il2CppCameraRigSessionAdapter(string runtimeDllPath)
            : this(new Il2CppCameraRigClient(runtimeDllPath), ownsClient: true)
        {
        }

        public Il2CppCameraRigSessionAdapter(Il2CppCameraRigClient runtimeClient, bool ownsClient = true)
        {
            client = runtimeClient ?? throw new ArgumentNullException(nameof(runtimeClient));
            this.ownsClient = ownsClient;
        }

        static bool IsValidPose(in UgevrIl2CppRigPoseNative pose)
        {
            if (!float.IsFinite(pose.PosX) || !float.IsFinite(pose.PosY) || !float.IsFinite(pose.PosZ))
                return false;
            if (!float.IsFinite(pose.RotX) || !float.IsFinite(pose.RotY) ||
                !float.IsFinite(pose.RotZ) || !float.IsFinite(pose.RotW))
                return false;
            float normSq = pose.RotX * pose.RotX + pose.RotY * pose.RotY +
                           pose.RotZ * pose.RotZ + pose.RotW * pose.RotW;
            return MathF.Abs(normSq - 1.0f) <= UnitQuatNormSqTolerance;
        }

        bool TryBeginOwnerCall(
            bool allowWhileDraining,
            out Il2CppCameraRigSessionAdapter previousSession,
            out UgevrIl2CppRigStatus rejectStatus)
        {
            previousSession = currentCallSession;
            if (ReferenceEquals(currentCallSession, this))
            {
                rejectStatus = UgevrIl2CppRigStatus.Busy;
                return false;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            lock (sessionLock)
            {
                if (disposed || !initialized)
                {
                    rejectStatus = UgevrIl2CppRigStatus.NotInitialized;
                    return false;
                }
                if (callerTid != ownerManagedThreadId)
                {
                    rejectStatus = UgevrIl2CppRigStatus.WrongThread;
                    return false;
                }
                if (inNativeCall)
                {
                    rejectStatus = UgevrIl2CppRigStatus.Busy;
                    return false;
                }
                if ((draining || disposePending) && !allowWhileDraining)
                {
                    rejectStatus = UgevrIl2CppRigStatus.ShuttingDown;
                    return false;
                }
                inNativeCall = true;
            }

            currentCallSession = this;
            rejectStatus = UgevrIl2CppRigStatus.Ok;
            return true;
        }

        public UgevrIl2CppRigStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppRigAbiMode abiOverride = UgevrIl2CppRigAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppRigStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppCameraRigSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed) return UgevrIl2CppRigStatus.NotInitialized;
                if (inNativeCall) return UgevrIl2CppRigStatus.Busy;
                if (draining || disposePending) return UgevrIl2CppRigStatus.ShuttingDown;
                if (initialized) return UgevrIl2CppRigStatus.AlreadyInitialized;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.Initialize(gameAssemblyModule, abiOverride);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok)
                    {
                        initialized = true;
                        draining = false;
                        ownerManagedThreadId = callerTid;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus ReadWorldPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryBeginOwnerCall(true, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.ReadWorldPose(transformObject, out pose);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok) poseReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus ReadLocalPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryBeginOwnerCall(true, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.ReadLocalPose(transformObject, out pose);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok) poseReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus WriteWorldPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!IsValidPose(in pose)) return UgevrIl2CppRigStatus.InvalidValue;
            if (!TryBeginOwnerCall(false, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.WriteWorldPose(transformObject, in pose);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok) poseWrites++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus WriteLocalPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!IsValidPose(in pose)) return UgevrIl2CppRigStatus.InvalidValue;
            if (!TryBeginOwnerCall(false, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.WriteLocalPose(transformObject, in pose);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok) poseWrites++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus RestoreMount(IntPtr transformObject)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryBeginOwnerCall(true, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.RestoreMount(transformObject);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok) mountRestorations++;
                    else if (status != UgevrIl2CppRigStatus.NotTracked && status != UgevrIl2CppRigStatus.InvalidArgument)
                        restoreFailures++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus RestoreAll(out UgevrIl2CppRigRestoreSummaryNative summary)
        {
            summary = default;
            if (!TryBeginOwnerCall(true, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.RestoreAll(out summary);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    mountRestorations += summary.RestoredCount;
                    if (status != UgevrIl2CppRigStatus.Ok) restoreFailures++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        // Restores all tracked rig mounts across a Unity scene transition, surfacing any restore error.
        public UgevrIl2CppRigStatus OnSceneTransition(out UgevrIl2CppRigRestoreSummaryNative summary)
        {
            summary = default;
            if (!TryBeginOwnerCall(false, out Il2CppCameraRigSessionAdapter prev, out UgevrIl2CppRigStatus reject))
                return reject;

            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            try
            {
                status = client.RestoreAll(out summary);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    sceneTransitionRestores++;
                    mountRestorations += summary.RestoredCount;
                    if (status != UgevrIl2CppRigStatus.Ok) restoreFailures++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppRigStatus Shutdown()
        {
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppRigStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppCameraRigSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed) return UgevrIl2CppRigStatus.NotInitialized;
                if (!initialized) return UgevrIl2CppRigStatus.Ok;
                if (callerTid != ownerManagedThreadId) return UgevrIl2CppRigStatus.WrongThread;
                if (inNativeCall) return UgevrIl2CppRigStatus.Busy;
                draining = true;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppRigStatus status = UgevrIl2CppRigStatus.InternalError;
            bool finalizeOwnedClientDispose = false;
            try
            {
                status = client.Shutdown();
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppRigStatus.Ok)
                    {
                        initialized = false;
                        draining = false;
                        ownerManagedThreadId = 0;
                        if (disposePending && !disposed)
                        {
                            disposed = true;
                            finalizeOwnedClientDispose = ownsClient;
                        }
                    }
                    else
                    {
                        restoreFailures++;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }

                if (finalizeOwnedClientDispose)
                {
                    client.Dispose();
                }
            }
        }

        public UgevrIl2CppRigStatus ReadDiagnostics(out Il2CppCameraRigSessionDiagnostics diagnostics)
        {
            diagnostics = default;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppRigStatus.Busy;

            bool isDisposedSnapshot;
            bool pendingSnapshot;
            lock (sessionLock)
            {
                diagnostics.Initialized = initialized;
                diagnostics.Draining = draining;
                diagnostics.DisposePending = disposePending;
                diagnostics.Disposed = disposed;
                diagnostics.OwnerManagedThreadId = ownerManagedThreadId;
                diagnostics.PoseReads = poseReads;
                diagnostics.PoseWrites = poseWrites;
                diagnostics.MountRestorations = mountRestorations;
                diagnostics.SceneTransitionRestores = sceneTransitionRestores;
                diagnostics.RestoreFailures = restoreFailures;
                isDisposedSnapshot = disposed;
                pendingSnapshot = disposePending && !disposed;
            }

            diagnostics.RetainedNativeLibraryOnDispose = pendingSnapshot || client.RetainedNativeLibraryOnDispose;
            if (!isDisposedSnapshot)
            {
                if (client.ReadDiagnostics(out diagnostics.NativeDiagnostics) == UgevrIl2CppRigStatus.Ok)
                {
                    diagnostics.TrackedMountCount = diagnostics.NativeDiagnostics.TrackedMountCount;
                    diagnostics.HasNativeDiagnostics = true;
                }
                else
                {
                    diagnostics.NativeDiagnostics = default;
                }
            }
            return UgevrIl2CppRigStatus.Ok;
        }

        public void Dispose()
        {
            bool isReentrant = ReferenceEquals(currentCallSession, this);
            int callerTid = Environment.CurrentManagedThreadId;
            bool canTryOwnerShutdown = false;
            bool finalizeImmediately = false;

            lock (sessionLock)
            {
                if (disposed) return;
                disposePending = true;
                draining = true;

                if (isReentrant)
                {
                    // Reentrant Dispose() from inside a native callback: quiesce future pose
                    // writes without deadlocking, and keep Restore/Shutdown usable on this adapter.
                    return;
                }

                while (inNativeCall)
                {
                    Monitor.Wait(sessionLock);
                }

                if (disposed) return;

                if (!initialized)
                {
                    disposed = true;
                    finalizeImmediately = ownsClient;
                }
                else if (callerTid == ownerManagedThreadId)
                {
                    canTryOwnerShutdown = true;
                }
            }

            if (canTryOwnerShutdown)
            {
                _ = Shutdown();
            }
            else if (finalizeImmediately)
            {
                client.Dispose();
            }
        }
    }
}
