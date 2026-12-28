using System;
using Status = Ugevr.Il2Cpp.UgevrIl2CppRigStatus;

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

        readonly Il2CppCameraRigClient client;
        readonly NativeSession<Status> session;

        ulong poseReads;
        ulong poseWrites;
        ulong mountRestorations;
        ulong sceneTransitionRestores;
        ulong restoreFailures;

        public uint LoadedAbiVersion => client.LoadedAbiVersion;
        public bool IsDisposed { get { lock (session.Gate) return session.Disposed; } }
        public bool IsDisposePending { get { lock (session.Gate) return session.DisposePending; } }
        public bool IsDraining { get { lock (session.Gate) return session.Draining; } }
        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                lock (session.Gate)
                    if (session.DisposePending && !session.Disposed) return true;
                return client.RetainedNativeLibraryOnDispose;
            }
        }

        public Il2CppCameraRigSessionAdapter(string runtimeDllPath)
            : this(new Il2CppCameraRigClient(runtimeDllPath), ownsClient: true)
        {
        }

        public Il2CppCameraRigSessionAdapter(Il2CppCameraRigClient runtimeClient, bool ownsClient = true)
        {
            client = runtimeClient ?? throw new ArgumentNullException(nameof(runtimeClient));
            session = new NativeSession<Status>(ownsClient ? client : null, client.Shutdown, OnShutdown,
                Status.Ok, Status.NotInitialized, Status.WrongThread, Status.Busy, Status.ShuttingDown);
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

        public Status Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppRigAbiMode abiOverride = UgevrIl2CppRigAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return Status.InvalidArgument;
            using var call = session.BeginInitialize(Status.AlreadyInitialized);
            if (!call.Admitted) return call.Rejection;
            var status = client.Initialize(gameAssemblyModule, abiOverride);
            if (status == Status.Ok) lock (session.Gate) session.SetOwner();
            return status;
        }

        public Status ReadWorldPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return Status.InvalidArgument;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;
            var status = client.ReadWorldPose(transformObject, out pose);
            if (status == Status.Ok) lock (session.Gate) poseReads++;
            return status;
        }

        public Status ReadLocalPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return Status.InvalidArgument;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;
            var status = client.ReadLocalPose(transformObject, out pose);
            if (status == Status.Ok) lock (session.Gate) poseReads++;
            return status;
        }

        public Status WriteWorldPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return Status.InvalidArgument;
            if (!IsValidPose(in pose)) return Status.InvalidValue;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.WriteWorldPose(transformObject, in pose);
            if (status == Status.Ok) lock (session.Gate) poseWrites++;
            return status;
        }

        public Status WriteLocalPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return Status.InvalidArgument;
            if (!IsValidPose(in pose)) return Status.InvalidValue;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.WriteLocalPose(transformObject, in pose);
            if (status == Status.Ok) lock (session.Gate) poseWrites++;
            return status;
        }

        public Status RestoreMount(IntPtr transformObject)
        {
            if (transformObject == IntPtr.Zero) return Status.InvalidArgument;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;

            Status status = Status.InternalError;
            try
            {
                status = client.RestoreMount(transformObject);
                return status;
            }
            finally
            {
                lock (session.Gate)
                {
                    if (status == Status.Ok) mountRestorations++;
                    else if (status != Status.NotTracked && status != Status.InvalidArgument)
                        restoreFailures++;
                }
            }
        }

        public Status RestoreAll(out UgevrIl2CppRigRestoreSummaryNative summary)
            => RestoreAll(false, out summary);

        public Status OnSceneTransition(out UgevrIl2CppRigRestoreSummaryNative summary)
            => RestoreAll(true, out summary);

        Status RestoreAll(bool sceneTransition, out UgevrIl2CppRigRestoreSummaryNative summary)
        {
            summary = default;
            using var call = session.BeginCall(allowWhileDraining: !sceneTransition);
            if (!call.Admitted) return call.Rejection;
            Status status = Status.InternalError;
            try
            {
                status = client.RestoreAll(out summary);
                return status;
            }
            finally
            {
                lock (session.Gate)
                {
                    if (sceneTransition) sceneTransitionRestores++;
                    mountRestorations += summary.RestoredCount;
                    if (status != Status.Ok) restoreFailures++;
                }
            }
        }

        public Status Shutdown() => session.Shutdown();

        void OnShutdown(bool stopped)
        {
            if (!stopped) restoreFailures++;
        }

        public Status ReadDiagnostics(out Il2CppCameraRigSessionDiagnostics diagnostics)
        {
            diagnostics = default;
            lock (session.Gate)
            {
                if (session.Reentrant) return Status.Busy;
                diagnostics.Initialized = session.Initialized;
                diagnostics.Draining = session.Draining;
                diagnostics.DisposePending = session.DisposePending;
                diagnostics.Disposed = session.Disposed;
                diagnostics.OwnerManagedThreadId = session.OwnerManagedThreadId;
                diagnostics.PoseReads = poseReads;
                diagnostics.PoseWrites = poseWrites;
                diagnostics.MountRestorations = mountRestorations;
                diagnostics.SceneTransitionRestores = sceneTransitionRestores;
                diagnostics.RestoreFailures = restoreFailures;
            }

            diagnostics.RetainedNativeLibraryOnDispose = (diagnostics.DisposePending && !diagnostics.Disposed) || client.RetainedNativeLibraryOnDispose;
            if (!diagnostics.Disposed)
            {
                if (client.ReadDiagnostics(out diagnostics.NativeDiagnostics) == Status.Ok)
                {
                    diagnostics.TrackedMountCount = diagnostics.NativeDiagnostics.TrackedMountCount;
                    diagnostics.HasNativeDiagnostics = true;
                }
                else
                {
                    diagnostics.NativeDiagnostics = default;
                }
            }
            return Status.Ok;
        }

        public void Dispose() => session.Dispose();
    }
}
