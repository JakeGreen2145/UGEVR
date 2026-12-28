using System;
using Status = Ugevr.Il2Cpp.UgevrIl2CppAbiStatus;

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
        public Status Status;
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
        readonly Il2CppStereoRuntimeClient client;
        readonly NativeSession<Status> session;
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
        public bool IsDisposed { get { lock (session.Gate) return session.Disposed; } }
        public bool IsDisposePending { get { lock (session.Gate) return session.DisposePending; } }
        public bool IsDraining { get { lock (session.Gate) return session.Draining; } }
        public bool RetainedNativeLibraryOnDispose => client.RetainedNativeLibraryOnDispose;
        public ulong ActiveLeaseToken { get { lock (session.Gate) return activeLeaseToken; } }

        public Il2CppStereoSessionAdapter(string runtimeDllPath)
            : this(new Il2CppStereoRuntimeClient(runtimeDllPath), ownsClient: true)
        {
        }

        public Il2CppStereoSessionAdapter(Il2CppStereoRuntimeClient runtimeClient, bool ownsClient = true)
        {
            client = runtimeClient ?? throw new ArgumentNullException(nameof(runtimeClient));
            session = new NativeSession<Status>(ownsClient ? client : null, client.Shutdown, OnShutdown,
                Status.Ok, Status.NotInitialized, Status.WrongThread, Status.Busy, Status.ShuttingDown);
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

        static Status ValidateFrameRequest(in Il2CppStereoSessionFrameRequest req)
        {
            if (req.Width <= 0 || req.Width > 16384 || req.Height <= 0 || req.Height > 16384)
                return Status.InvalidValue;
            if (req.AntiAliasing != 1 && req.AntiAliasing != 2 && req.AntiAliasing != 4 && req.AntiAliasing != 8)
                return Status.InvalidValue;
            if (req.DepthBits < 0 || req.DepthBits > 32)
                return Status.InvalidValue;
            if (!IsValidRestoreMode(req.ViewMatrixRestoreMode) || !IsValidRestoreMode(req.ProjectionMatrixRestoreMode))
                return Status.InvalidValue;
            if (!IsFiniteMat4(in req.LeftWorldToCameraMatrix) ||
                !IsFiniteMat4(in req.LeftProjectionMatrix) ||
                !IsFiniteMat4(in req.RightWorldToCameraMatrix) ||
                !IsFiniteMat4(in req.RightProjectionMatrix))
                return Status.InvalidValue;
            if (req.RigRootName != null && req.RigRootName.Length >= 63)
                return Status.InvalidArgument;
            return Status.Ok;
        }

        NativeSession<Status>.Call BeginInitialize()
        {
            // The lease and initialization state must be checked in the same snapshot.
            lock (session.Gate)
                return session.BeginInitialize(activeLeaseToken != 0 ? Status.InFlightLeaseActive : Status.AlreadyInitialized);
        }

        public Status Initialize(
            IntPtr gameAssemblyModule,
            string unityVersionOverride = null,
            IntPtr fallbacks = default,
            IntPtr unmarshallObject = default,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default,
            ulong cameraArrayDataOffset = 0ul)
        {
            if (gameAssemblyModule == IntPtr.Zero) return Status.InvalidArgument;
            using var call = BeginInitialize();
            if (!call.Admitted) return call.Rejection;
            var status = client.Initialize(
                gameAssemblyModule,
                unityVersionOverride,
                fallbacks,
                unmarshallObject,
                marshalObject,
                marshalUser,
                cameraArrayDataOffset);
            if (status == Status.Ok)
            {
                lock (session.Gate)
                {
                    session.SetOwner();
                    activeLeaseToken = 0;
                    hasObservedSrp = false;
                    currentSrpGeneration = 0;
                    currentSrpKind = UgevrIl2CppSrpKind.Unknown;
                }
            }
            return status;
        }

        public Status PollSrp(out UgevrIl2CppSrpInfoNative srpInfo, out bool swapped)
        {
            srpInfo = default;
            swapped = false;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;
            var status = client.PollSrp(out srpInfo);
            if (status == Status.Ok)
            {
                lock (session.Gate) swapped = ObserveSrp(in srpInfo);
            }
            return status;
        }

        bool ObserveSrp(in UgevrIl2CppSrpInfoNative info)
        {
            srpPolls++;
            bool swapped = hasObservedSrp && (info.PipelineGeneration != currentSrpGeneration || info.Changed != 0);
            if (swapped) srpPipelineSwaps++;
            hasObservedSrp = true;
            currentSrpGeneration = info.PipelineGeneration;
            currentSrpKind = info.SrpKind;
            return swapped;
        }

        public Status RenderStereoFrame(
            in Il2CppStereoSessionFrameRequest request,
            out Il2CppStereoSessionFrameResult result)
        {
            result = default;
            using var call = session.BeginCall();
            if (!call.Admitted) return result.Status = call.Rejection;
            if (activeLeaseToken != 0)
            {
                lock (session.Gate) overlappingFramesRejected++;
                return result.Status = Status.InFlightLeaseActive;
            }
            result.Status = ValidateFrameRequest(in request);
            if (result.Status != Status.Ok) return result.Status;

            bool polledSrpOk = false;
            Status renderStatus = Status.InternalError;

            try
            {
                if (request.PollSrpThisFrame)
                {
                    Status srpSt = client.PollSrp(out result.SrpInfo);
                    polledSrpOk = (srpSt == Status.Ok);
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
                lock (session.Gate)
                {
                    if (polledSrpOk)
                    {
                        result.HasSrpInfo = true;
                        result.SrpSwapped = ObserveSrp(in result.SrpInfo);
                    }

                    framesAttempted++;
                    result.Status = renderStatus;

                    if (renderStatus == Status.Ok && result.Submission.HasValidLease != 0 && result.Submission.LeaseToken != 0ul)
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
                }
            }
        }

        public Status RetireFrameLease(ulong leaseToken)
        {
            if (leaseToken == 0ul) return Status.InvalidArgument;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;
            if (leaseToken != activeLeaseToken) return Status.InvalidArgument;
            var status = client.RetireFrameLease(leaseToken);
            if (status == Status.Ok)
            {
                lock (session.Gate)
                {
                    activeLeaseToken = 0;
                    leasesRetired++;
                }
            }
            return status;
        }

        public Status Shutdown() => session.Shutdown();

        void OnShutdown(bool stopped)
        {
            if (!stopped) return;
            activeLeaseToken = 0;
            hasObservedSrp = false;
        }

        public Status ReadDiagnostics(out Il2CppStereoSessionDiagnostics diagnostics)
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
                Status nativeSt = client.ReadDiagnostics(out UgevrIl2CppDiagnosticsNative nativeDiag);
                if (nativeSt == Status.Ok)
                {
                    diagnostics.NativeDiagnostics = nativeDiag;
                    diagnostics.HasNativeDiagnostics = true;
                }
            }
            return Status.Ok;
        }

        public void Dispose() => session.Dispose();
    }
}
