using System;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public struct Il2CppStereoSessionFrameRequest
    {
        public int Width;
        public int Height;
        public int GraphicsFormat;
        public int LegacyFormat;
        public int DepthStencilFormat;
        public int DepthBits;
        public int AntiAliasing;
        public bool ConfigureSrgb;
        public bool Srgb;
        public UgevrIl2CppMatrixRestoreMode ViewMatrixRestoreMode;
        public UgevrIl2CppMatrixRestoreMode ProjectionMatrixRestoreMode;
        public bool LookupRigRoot;
        public bool RigRootCaseInsensitive;
        public bool ForceRediscover;
        public uint MaxRigRootAscent;
        public IntPtr OverrideCamera;
        public string RigRootName;
        public Il2CppMat4 LeftWorldToCameraMatrix;
        public Il2CppMat4 LeftProjectionMatrix;
        public Il2CppMat4 RightWorldToCameraMatrix;
        public Il2CppMat4 RightProjectionMatrix;
        public bool PollSrpThisFrame;
    }

    public struct Il2CppStereoSessionFrameResult
    {
        public UgevrIl2CppAbiStatus Status;
        public UgevrIl2CppSrpInfoNative SrpInfo;
        public bool HasSrpInfo;
        public bool SrpSwapped;
        public UgevrIl2CppSubmissionNative Submission;
        public ulong LeaseToken;
        public bool RequiresLeaseRetirement;
    }

    public struct Il2CppStereoSessionDiagnostics
    {
        public bool Initialized;
        public bool Draining;
        public bool DisposePending;
        public bool Disposed;
        public bool RetainedNativeLibraryOnDispose;
        public int OwnerManagedThreadId;
        public ulong ActiveLeaseToken;
        public uint CurrentSrpGeneration;
        public UgevrIl2CppSrpKind CurrentSrpKind;
        public ulong FramesAttempted;
        public ulong FramesRendered;
        public ulong FramesFailed;
        public ulong OverlappingFramesRejected;
        public ulong LeasesRetired;
        public ulong PartialRenderLeasesRetained;
        public ulong SrpPolls;
        public ulong SrpPipelineSwaps;
        public UgevrIl2CppDiagnosticsNative NativeDiagnostics;
        public bool HasNativeDiagnostics;
    }

    // High-level zero-allocation managed stereo session adapter composing Il2CppStereoRuntimeClient.
    // Enforces strict owner-thread discipline, per-frame SRP pipeline swap tracking, single-active
    // GPU frame lease custody (including partial-render retained leases), fail-closed matrix restore
    // mode validation, retryable quiescing Shutdown(), and safe Dispose() without premature DLL unload.
    public sealed unsafe class Il2CppStereoSessionAdapter : IDisposable
    {
        [ThreadStatic]
        static Il2CppStereoSessionAdapter currentCallSession;

        readonly object sessionLock = new object();
        readonly Il2CppStereoRuntimeClient client;
        readonly bool ownsClient;

        bool initialized;
        bool draining;
        bool disposePending;
        bool disposed;
        bool inNativeCall;
        int ownerManagedThreadId;
        ulong activeLeaseToken;

        bool hasObservedSrp;
        uint currentSrpGeneration;
        UgevrIl2CppSrpKind currentSrpKind;

        ulong framesAttempted;
        ulong framesRendered;
        ulong framesFailed;
        ulong overlappingFramesRejected;
        ulong leasesRetired;
        ulong partialRenderLeasesRetained;
        ulong srpPolls;
        ulong srpPipelineSwaps;

        public uint LoadedAbiVersion => client.LoadedAbiVersion;
        public bool IsDisposed { get { lock (sessionLock) return disposed; } }
        public bool IsDisposePending { get { lock (sessionLock) return disposePending; } }
        public bool IsDraining { get { lock (sessionLock) return draining; } }
        public bool RetainedNativeLibraryOnDispose => client.RetainedNativeLibraryOnDispose;
        public ulong ActiveLeaseToken { get { lock (sessionLock) return activeLeaseToken; } }

        public Il2CppStereoSessionAdapter(string runtimeDllPath)
            : this(new Il2CppStereoRuntimeClient(runtimeDllPath), ownsClient: true)
        {
        }

        public Il2CppStereoSessionAdapter(Il2CppStereoRuntimeClient runtimeClient, bool ownsClient = true)
        {
            client = runtimeClient ?? throw new ArgumentNullException(nameof(runtimeClient));
            this.ownsClient = ownsClient;
        }

        static bool IsValidRestoreMode(UgevrIl2CppMatrixRestoreMode mode)
        {
            return mode == UgevrIl2CppMatrixRestoreMode.ResetToAutomatic ||
                   mode == UgevrIl2CppMatrixRestoreMode.RestoreCapturedMatrix;
        }

        static bool IsFiniteMat4(in Il2CppMat4 mat)
        {
            fixed (float* p = mat.M)
            {
                for (int i = 0; i < 16; i++)
                {
                    if (!float.IsFinite(p[i])) return false;
                }
            }
            return true;
        }

        static UgevrIl2CppAbiStatus ValidateFrameRequest(in Il2CppStereoSessionFrameRequest req)
        {
            if (req.Width <= 0 || req.Width > 16384 || req.Height <= 0 || req.Height > 16384)
                return UgevrIl2CppAbiStatus.InvalidValue;
            if (req.AntiAliasing != 1 && req.AntiAliasing != 2 && req.AntiAliasing != 4 && req.AntiAliasing != 8)
                return UgevrIl2CppAbiStatus.InvalidValue;
            if (req.DepthBits < 0 || req.DepthBits > 32)
                return UgevrIl2CppAbiStatus.InvalidValue;
            if (!IsValidRestoreMode(req.ViewMatrixRestoreMode) || !IsValidRestoreMode(req.ProjectionMatrixRestoreMode))
                return UgevrIl2CppAbiStatus.InvalidValue;
            if (!IsFiniteMat4(in req.LeftWorldToCameraMatrix) ||
                !IsFiniteMat4(in req.LeftProjectionMatrix) ||
                !IsFiniteMat4(in req.RightWorldToCameraMatrix) ||
                !IsFiniteMat4(in req.RightProjectionMatrix))
                return UgevrIl2CppAbiStatus.InvalidValue;
            if (req.RigRootName != null && req.RigRootName.Length >= 63)
                return UgevrIl2CppAbiStatus.InvalidArgument;
            return UgevrIl2CppAbiStatus.Ok;
        }

        public UgevrIl2CppAbiStatus Initialize(
            IntPtr gameAssemblyModule,
            string unityVersionOverride = null,
            IntPtr fallbacks = default,
            IntPtr unmarshallObject = default,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default,
            ulong cameraArrayDataOffset = 0ul)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppAbiStatus.InvalidArgument;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppAbiStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppStereoSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed) return UgevrIl2CppAbiStatus.NotInitialized;
                if (inNativeCall) return UgevrIl2CppAbiStatus.Busy;
                if (draining || disposePending) return UgevrIl2CppAbiStatus.ShuttingDown;
                if (activeLeaseToken != 0ul) return UgevrIl2CppAbiStatus.InFlightLeaseActive;
                if (initialized) return UgevrIl2CppAbiStatus.AlreadyInitialized;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppAbiStatus status = UgevrIl2CppAbiStatus.InternalError;
            try
            {
                status = client.Initialize(
                    gameAssemblyModule,
                    unityVersionOverride,
                    fallbacks,
                    unmarshallObject,
                    marshalObject,
                    marshalUser,
                    cameraArrayDataOffset);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppAbiStatus.Ok)
                    {
                        initialized = true;
                        draining = false;
                        ownerManagedThreadId = callerTid;
                        activeLeaseToken = 0ul;
                        hasObservedSrp = false;
                        currentSrpGeneration = 0u;
                        currentSrpKind = UgevrIl2CppSrpKind.Unknown;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppAbiStatus PollSrp(out UgevrIl2CppSrpInfoNative srpInfo, out bool swapped)
        {
            srpInfo = default;
            swapped = false;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppAbiStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppStereoSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed || !initialized) return UgevrIl2CppAbiStatus.NotInitialized;
                if (callerTid != ownerManagedThreadId) return UgevrIl2CppAbiStatus.WrongThread;
                if (inNativeCall) return UgevrIl2CppAbiStatus.Busy;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppAbiStatus status = UgevrIl2CppAbiStatus.InternalError;
            try
            {
                status = client.PollSrp(out srpInfo);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppAbiStatus.Ok)
                    {
                        srpPolls++;
                        if (hasObservedSrp &&
                            (srpInfo.PipelineGeneration != currentSrpGeneration || srpInfo.Changed != 0))
                        {
                            srpPipelineSwaps++;
                            swapped = true;
                        }
                        hasObservedSrp = true;
                        currentSrpGeneration = srpInfo.PipelineGeneration;
                        currentSrpKind = srpInfo.SrpKind;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppAbiStatus RenderStereoFrame(
            in Il2CppStereoSessionFrameRequest request,
            out Il2CppStereoSessionFrameResult result)
        {
            result = default;
            if (ReferenceEquals(currentCallSession, this))
            {
                result.Status = UgevrIl2CppAbiStatus.Busy;
                return UgevrIl2CppAbiStatus.Busy;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppStereoSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed || !initialized)
                {
                    result.Status = UgevrIl2CppAbiStatus.NotInitialized;
                    return UgevrIl2CppAbiStatus.NotInitialized;
                }
                if (callerTid != ownerManagedThreadId)
                {
                    result.Status = UgevrIl2CppAbiStatus.WrongThread;
                    return UgevrIl2CppAbiStatus.WrongThread;
                }
                if (inNativeCall)
                {
                    result.Status = UgevrIl2CppAbiStatus.Busy;
                    return UgevrIl2CppAbiStatus.Busy;
                }
                if (draining)
                {
                    result.Status = UgevrIl2CppAbiStatus.ShuttingDown;
                    return UgevrIl2CppAbiStatus.ShuttingDown;
                }
                if (activeLeaseToken != 0ul)
                {
                    overlappingFramesRejected++;
                    result.Status = UgevrIl2CppAbiStatus.InFlightLeaseActive;
                    return UgevrIl2CppAbiStatus.InFlightLeaseActive;
                }
                UgevrIl2CppAbiStatus validSt = ValidateFrameRequest(in request);
                if (validSt != UgevrIl2CppAbiStatus.Ok)
                {
                    result.Status = validSt;
                    return validSt;
                }
                inNativeCall = true;
            }

            currentCallSession = this;
            bool polledSrpOk = false;
            UgevrIl2CppAbiStatus renderStatus = UgevrIl2CppAbiStatus.InternalError;

            try
            {
                if (request.PollSrpThisFrame)
                {
                    UgevrIl2CppAbiStatus srpSt = client.PollSrp(out result.SrpInfo);
                    polledSrpOk = (srpSt == UgevrIl2CppAbiStatus.Ok);
                    if (!polledSrpOk) result.SrpInfo = default;
                }

                UgevrIl2CppFrameDescNative nativeDesc = default;
                nativeDesc.Width = request.Width;
                nativeDesc.Height = request.Height;
                nativeDesc.GraphicsFormat = request.GraphicsFormat;
                nativeDesc.LegacyFormat = request.LegacyFormat;
                nativeDesc.DepthStencilFormat = request.DepthStencilFormat;
                nativeDesc.DepthBits = request.DepthBits;
                nativeDesc.AntiAliasing = request.AntiAliasing;
                nativeDesc.ConfigureSrgb = request.ConfigureSrgb ? (byte)1 : (byte)0;
                nativeDesc.Srgb = request.Srgb ? (byte)1 : (byte)0;
                nativeDesc.ViewMatrixRestoreMode = (byte)request.ViewMatrixRestoreMode;
                nativeDesc.ProjectionMatrixRestoreMode = (byte)request.ProjectionMatrixRestoreMode;
                nativeDesc.LookupRigRoot = request.LookupRigRoot ? (byte)1 : (byte)0;
                nativeDesc.RigRootCaseInsensitive = request.RigRootCaseInsensitive ? (byte)1 : (byte)0;
                nativeDesc.ForceRediscover = request.ForceRediscover ? (byte)1 : (byte)0;
                nativeDesc.MaxRigRootAscent = request.MaxRigRootAscent;
                nativeDesc.OverrideCamera = request.OverrideCamera;
                nativeDesc.LeftWorldToCameraMatrix = request.LeftWorldToCameraMatrix;
                nativeDesc.LeftProjectionMatrix = request.LeftProjectionMatrix;
                nativeDesc.RightWorldToCameraMatrix = request.RightWorldToCameraMatrix;
                nativeDesc.RightProjectionMatrix = request.RightProjectionMatrix;

                renderStatus = client.RenderStereoFrame(ref nativeDesc, out result.Submission, request.RigRootName);
                return renderStatus;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (polledSrpOk)
                    {
                        srpPolls++;
                        result.HasSrpInfo = true;
                        if (hasObservedSrp &&
                            (result.SrpInfo.PipelineGeneration != currentSrpGeneration || result.SrpInfo.Changed != 0))
                        {
                            srpPipelineSwaps++;
                            result.SrpSwapped = true;
                        }
                        hasObservedSrp = true;
                        currentSrpGeneration = result.SrpInfo.PipelineGeneration;
                        currentSrpKind = result.SrpInfo.SrpKind;
                    }

                    framesAttempted++;
                    result.Status = renderStatus;

                    if (renderStatus == UgevrIl2CppAbiStatus.Ok && result.Submission.HasValidLease != 0 && result.Submission.LeaseToken != 0ul)
                    {
                        framesRendered++;
                        activeLeaseToken = result.Submission.LeaseToken;
                        result.LeaseToken = result.Submission.LeaseToken;
                        result.RequiresLeaseRetirement = true;
                    }
                    else
                    {
                        framesFailed++;
                        if (result.Submission.LeaseRetained != 0 && result.Submission.LeaseToken != 0ul)
                        {
                            // Partial-render failure still holds GPU custody; caller must retire this lease.
                            partialRenderLeasesRetained++;
                            activeLeaseToken = result.Submission.LeaseToken;
                            result.LeaseToken = result.Submission.LeaseToken;
                            result.RequiresLeaseRetirement = true;
                        }
                    }

                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppAbiStatus RetireFrameLease(ulong leaseToken)
        {
            if (leaseToken == 0ul) return UgevrIl2CppAbiStatus.InvalidArgument;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppAbiStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppStereoSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed || !initialized) return UgevrIl2CppAbiStatus.NotInitialized;
                if (callerTid != ownerManagedThreadId) return UgevrIl2CppAbiStatus.WrongThread;
                if (inNativeCall) return UgevrIl2CppAbiStatus.Busy;
                if (activeLeaseToken == 0ul || leaseToken != activeLeaseToken)
                    return UgevrIl2CppAbiStatus.InvalidArgument;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppAbiStatus status = UgevrIl2CppAbiStatus.InternalError;
            try
            {
                status = client.RetireFrameLease(leaseToken);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppAbiStatus.Ok)
                    {
                        activeLeaseToken = 0ul;
                        leasesRetired++;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppAbiStatus Shutdown()
        {
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppAbiStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppStereoSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed) return UgevrIl2CppAbiStatus.NotInitialized;
                if (!initialized) return UgevrIl2CppAbiStatus.Ok;
                if (callerTid != ownerManagedThreadId) return UgevrIl2CppAbiStatus.WrongThread;
                if (inNativeCall) return UgevrIl2CppAbiStatus.Busy;
                draining = true;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppAbiStatus status = UgevrIl2CppAbiStatus.InternalError;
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
                    if (status == UgevrIl2CppAbiStatus.Ok)
                    {
                        initialized = false;
                        draining = false;
                        ownerManagedThreadId = 0;
                        activeLeaseToken = 0ul;
                        hasObservedSrp = false;
                        if (disposePending && !disposed)
                        {
                            disposed = true;
                            finalizeOwnedClientDispose = ownsClient;
                        }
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

        public UgevrIl2CppAbiStatus ReadDiagnostics(out Il2CppStereoSessionDiagnostics diagnostics)
        {
            diagnostics = default;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppAbiStatus.Busy;

            lock (sessionLock)
            {
                diagnostics.Initialized = initialized;
                diagnostics.Draining = draining;
                diagnostics.DisposePending = disposePending;
                diagnostics.Disposed = disposed;
                diagnostics.OwnerManagedThreadId = ownerManagedThreadId;
                diagnostics.ActiveLeaseToken = activeLeaseToken;
                diagnostics.CurrentSrpGeneration = currentSrpGeneration;
                diagnostics.CurrentSrpKind = currentSrpKind;
                diagnostics.FramesAttempted = framesAttempted;
                diagnostics.FramesRendered = framesRendered;
                diagnostics.FramesFailed = framesFailed;
                diagnostics.OverlappingFramesRejected = overlappingFramesRejected;
                diagnostics.LeasesRetired = leasesRetired;
                diagnostics.PartialRenderLeasesRetained = partialRenderLeasesRetained;
                diagnostics.SrpPolls = srpPolls;
                diagnostics.SrpPipelineSwaps = srpPipelineSwaps;
            }

            diagnostics.RetainedNativeLibraryOnDispose = client.RetainedNativeLibraryOnDispose;
            if (!diagnostics.Disposed)
            {
                UgevrIl2CppAbiStatus nativeSt = client.ReadDiagnostics(out UgevrIl2CppDiagnosticsNative nativeDiag);
                if (nativeSt == UgevrIl2CppAbiStatus.Ok)
                {
                    diagnostics.NativeDiagnostics = nativeDiag;
                    diagnostics.HasNativeDiagnostics = true;
                }
            }
            return UgevrIl2CppAbiStatus.Ok;
        }

        public void Dispose()
        {
            bool isReentrant = ReferenceEquals(currentCallSession, this);
            int callerTid = Environment.CurrentManagedThreadId;
            bool needNativeShutdown = false;
            bool deferDisposal = false;

            lock (sessionLock)
            {
                if (disposed) return;
                disposePending = true;
                draining = true;

                if (isReentrant)
                {
                    // Reentrant Dispose() from inside a native callback (e.g. before a frame
                    // publishes its lease token): quiesce future frames and defer final disposal
                    // so RetireFrameLease() and Shutdown() remain available once the call returns.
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
                }
                else if (activeLeaseToken != 0ul || callerTid != ownerManagedThreadId)
                {
                    // Keep adapter & owned client alive so the owner thread can retire the active
                    // GPU lease and complete Shutdown() cleanly without losing custody.
                    deferDisposal = true;
                    needNativeShutdown = (callerTid == ownerManagedThreadId);
                    if (needNativeShutdown)
                    {
                        inNativeCall = true;
                    }
                }
                else
                {
                    needNativeShutdown = true;
                    inNativeCall = true;
                }
            }

            if (needNativeShutdown)
            {
                Il2CppStereoSessionAdapter prev = currentCallSession;
                currentCallSession = this;
                UgevrIl2CppAbiStatus shutSt = UgevrIl2CppAbiStatus.InternalError;
                bool finalizeOwnedClientDispose = false;
                try
                {
                    shutSt = client.Shutdown();
                }
                finally
                {
                    currentCallSession = prev;
                    lock (sessionLock)
                    {
                        if (!deferDisposal && shutSt == UgevrIl2CppAbiStatus.Ok)
                        {
                            initialized = false;
                            draining = false;
                            ownerManagedThreadId = 0;
                            activeLeaseToken = 0ul;
                            hasObservedSrp = false;
                            disposed = true;
                            finalizeOwnedClientDispose = ownsClient;
                        }
                        inNativeCall = false;
                        Monitor.PulseAll(sessionLock);
                    }

                    if (finalizeOwnedClientDispose)
                    {
                        client.Dispose();
                    }
                }
                return;
            }

            if (!deferDisposal && ownsClient)
            {
                client.Dispose();
            }
        }
    }
}
