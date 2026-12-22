using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppAbiStatus : int
    {
        Ok = 0,
        NotInitialized = 1,
        AlreadyInitialized = 2,
        ShuttingDown = 3,
        WrongThread = 4,
        InvalidArgument = 5,
        InvalidValue = 6,
        AbiVersionMismatch = 7,
        StructSizeMismatch = 8,
        MissingCapabilities = 9,
        PoolError = 10,
        QuarantineFull = 11,
        LeaseCapacityReached = 12,
        InFlightLeaseActive = 13,
        NoPrimaryCamera = 14,
        DestroyedObject = 15,
        ReadFault = 16,
        RenderFailed = 17,
        RollbackFailed = 18,
        OutOfMemory = 19,
        InternalError = 20,
        Busy = 21
    }

    public enum UgevrIl2CppSrpKind : uint
    {
        Unknown = 0,
        BuiltIn = 1,
        URP = 2,
        HDRP = 3,
        CustomSrp = 4
    }

    public enum UgevrIl2CppMatrixRestoreMode : byte
    {
        Unspecified = 0,
        ResetToAutomatic = 1,
        RestoreCapturedMatrix = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public IntPtr UnityVersionOverride;
        public IntPtr Fallbacks;
        public IntPtr UnmarshallObject;
        public IntPtr MarshalObject;
        public IntPtr MarshalUser;
        public ulong CameraArrayDataOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppSrpInfoNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public int DiscoveryStatus;
        public uint Kind;
        public uint Source;
        public uint PipelineGeneration;
        public byte Changed;
        public byte IsLightweightLegacyUrp;
        public byte IsCustomSubclassOfStandardSrp;
        public byte Reserved;
        public uint Reserved2;
        public IntPtr PipelineAssetObject;
        public IntPtr PipelineAssetNativePtr;
        public IntPtr PipelineInstanceObject;
        public fixed byte ClassNamespace[128];
        public fixed byte ClassName[128];

        public UgevrIl2CppSrpKind SrpKind => (UgevrIl2CppSrpKind)Kind;

        public string ReadClassNamespace()
        {
            fixed (byte* p = ClassNamespace)
            {
                int len = 0;
                while (len < 128 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }

        public string ReadClassName()
        {
            fixed (byte* p = ClassName)
            {
                int len = 0;
                while (len < 128 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppFrameDescNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public int Width;
        public int Height;
        public int GraphicsFormat;
        public int LegacyFormat;
        public int DepthStencilFormat;
        public int DepthBits;
        public int AntiAliasing;
        public byte ConfigureSrgb;
        public byte Srgb;
        public byte ViewMatrixRestoreMode;
        public byte ProjectionMatrixRestoreMode;
        public byte LookupRigRoot;
        public byte RigRootCaseInsensitive;
        public byte ForceRediscover;
        public byte Reserved;
        public uint MaxRigRootAscent;
        public uint Reserved2;
        public IntPtr OverrideCamera;
        public IntPtr RigRootName;
        public Il2CppMat4 LeftWorldToCameraMatrix;
        public Il2CppMat4 LeftProjectionMatrix;
        public Il2CppMat4 RightWorldToCameraMatrix;
        public Il2CppMat4 RightProjectionMatrix;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppSubmissionNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public int HostStatus;
        public int PoolStatus;
        public int CoordinatorStatus;
        public uint TextureGeneration;
        public ulong LeaseToken;
        public byte HasValidLease;
        public byte LeaseRetained;
        public byte ReallocatedTextures;
        public byte LeftEyeRenderAttempted;
        public byte LeftEyeRendered;
        public byte RightEyeRenderAttempted;
        public byte RightEyeRendered;
        public byte RestoredCleanly;
        public byte CameraDestroyedMidFrame;
        public byte HasRigRoot;
        public byte HasRigRootPose;
        public byte Srgb;
        public int Width;
        public int Height;
        public int GraphicsFormat;
        public int AntiAliasing;
        public IntPtr LeftNativeTexturePtr;
        public IntPtr RightNativeTexturePtr;
        public IntPtr LeftNativeDepthBufferPtr;
        public IntPtr RightNativeDepthBufferPtr;
        public IntPtr CameraObject;
        public float NearClip;
        public float FarClip;
        public Il2CppVec3 RigRootPosition;
        public Il2CppQuat RigRootRotation;
        public fixed byte CameraName[64];
        public fixed byte RigRootName[64];

        public string ReadCameraName()
        {
            fixed (byte* p = CameraName)
            {
                int len = 0;
                while (len < 64 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }

        public string ReadRigRootName()
        {
            fixed (byte* p = RigRootName)
            {
                int len = 0;
                while (len < 64 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint RenderTextureAbi;
        public uint SrpAbi;
        public uint ActiveLeaseCount;
        public uint QuarantinedPairCount;
        public uint SrpGeneration;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasSrpDiscovery;
        public byte HasOutstandingLeases;
        public uint Reserved;
        public ulong FramesAttempted;
        public ulong FramesSucceeded;
        public ulong FramesFailed;
        public ulong AutoReleasedFailedLeases;
        public ulong RetainedPartialFailureLeases;
        public ulong RejectedWhilePairLeased;
        public ulong RetiredLeases;
        public ulong RejectedWhileShuttingDown;
        public ulong SrpTotalPolls;
        public ulong SrpSwapCount;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppStereoRuntime.dll.
    // Enforces strict ABI-version & struct-size checks, explicit RenderStereoFrame ->
    // RetireFrameLease GPU lease custody, quiescing retryable Shutdown(), and Dispose()
    // safety that never unloads the native DLL while GPU leases remain unretired or
    // another thread is inside ReadDiagnostics().
    public sealed unsafe class Il2CppStereoRuntimeClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        const int DisposedBit = unchecked((int)0x80000000);

        [ThreadStatic]
        static Il2CppStereoRuntimeClient currentCallClient;

        readonly object lifecycleLock = new object();
        IntPtr libraryHandle;
        bool disposed;
        bool retainedLibraryForUnprovenLeases;
        // High bit = DisposedBit; low 31 bits = active in-flight call count.
        // Lock-free on steady-state TryEnterCall/ExitCall; lifecycleLock is only taken
        // during Dispose() and on the final ExitCall() edge after DisposedBit is set.
        int callState;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppSrpInfoNative*, int> fnPollSrp;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppFrameDescNative*, UgevrIl2CppSubmissionNative*, int> fnRenderStereoFrame;
        readonly delegate* unmanaged[Cdecl]<ulong, int> fnRetireFrameLease;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppDiagnosticsNative*, int> fnReadDiagnostics;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool IsDisposed { get { lock (lifecycleLock) return disposed; } }
        public bool RetainedNativeLibraryOnDispose { get { lock (lifecycleLock) return retainedLibraryForUnprovenLeases; } }

        public Il2CppStereoRuntimeClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_Initialize");
                fnPollSrp = (delegate* unmanaged[Cdecl]<UgevrIl2CppSrpInfoNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_PollSrp");
                fnRenderStereoFrame = (delegate* unmanaged[Cdecl]<UgevrIl2CppFrameDescNative*, UgevrIl2CppSubmissionNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_RenderStereoFrame");
                fnRetireFrameLease = (delegate* unmanaged[Cdecl]<ulong, int>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_RetireFrameLease");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2Cpp_ReadDiagnostics");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppStereoRuntime.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
                }

                LoadedAbiVersion = ver;
                libraryHandle = handle;
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        bool TryEnterCall(out Il2CppStereoRuntimeClient previousClient)
        {
            previousClient = currentCallClient;
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if ((uint)state >= (uint)int.MaxValue) return false;
                if (Interlocked.CompareExchange(ref callState, state + 1, state) == state)
                {
                    currentCallClient = this;
                    return true;
                }
            }
        }

        void ExitCall(Il2CppStereoRuntimeClient previousClient)
        {
            currentCallClient = previousClient;
            if (Interlocked.Decrement(ref callState) == DisposedBit)
            {
                lock (lifecycleLock)
                {
                    Monitor.PulseAll(lifecycleLock);
                }
            }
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
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                byte* versionPtr = null;
                byte* stackBuf = stackalloc byte[64];
                if (!string.IsNullOrEmpty(unityVersionOverride))
                {
                    if (unityVersionOverride.Length >= 63) return UgevrIl2CppAbiStatus.InvalidArgument;
                    for (int i = 0; i < unityVersionOverride.Length; i++)
                    {
                        char ch = unityVersionOverride[i];
                        if (ch > 0x7F) return UgevrIl2CppAbiStatus.InvalidArgument;
                        stackBuf[i] = (byte)ch;
                    }
                    stackBuf[unityVersionOverride.Length] = 0;
                    versionPtr = stackBuf;
                }

                UgevrIl2CppInitParamsNative p = default;
                p.StructSize = (uint)sizeof(UgevrIl2CppInitParamsNative);
                p.AbiVersion = ExpectedAbiVersion;
                p.GameAssemblyModule = gameAssemblyModule;
                p.UnityVersionOverride = (IntPtr)versionPtr;
                p.Fallbacks = fallbacks;
                p.UnmarshallObject = unmarshallObject;
                p.MarshalObject = marshalObject;
                p.MarshalUser = marshalUser;
                p.CameraArrayDataOffset = cameraArrayDataOffset;
                return (UgevrIl2CppAbiStatus)fnInitialize(&p);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        // Raw InitParams overload for explicit ABI/struct-size contract testing.
        public UgevrIl2CppAbiStatus InitializeRaw(ref UgevrIl2CppInitParamsNative rawParams)
        {
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                fixed (UgevrIl2CppInitParamsNative* p = &rawParams)
                {
                    return (UgevrIl2CppAbiStatus)fnInitialize(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppAbiStatus PollSrp(out UgevrIl2CppSrpInfoNative info)
        {
            info = default;
            info.StructSize = (uint)sizeof(UgevrIl2CppSrpInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                fixed (UgevrIl2CppSrpInfoNative* p = &info)
                {
                    return (UgevrIl2CppAbiStatus)fnPollSrp(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        // Zero-allocation steady-state stereo render entry point.
        // Optional `rigRootName` (ASCII, <= 63 chars) is encoded onto the stack with 0 B heap allocation.
        public UgevrIl2CppAbiStatus RenderStereoFrame(
            ref UgevrIl2CppFrameDescNative frameDesc,
            out UgevrIl2CppSubmissionNative submission,
            string rigRootName = null)
        {
            submission = default;
            submission.StructSize = (uint)sizeof(UgevrIl2CppSubmissionNative);
            submission.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                IntPtr savedRigPtr = frameDesc.RigRootName;
                if (rigRootName != null)
                {
                    if (rigRootName.Length >= 63) return UgevrIl2CppAbiStatus.InvalidArgument;
                    byte* stackName = stackalloc byte[64];
                    for (int i = 0; i < rigRootName.Length; i++)
                    {
                        char ch = rigRootName[i];
                        if (ch > 0x7F) return UgevrIl2CppAbiStatus.InvalidArgument;
                        stackName[i] = (byte)ch;
                    }
                    stackName[rigRootName.Length] = 0;
                    frameDesc.RigRootName = (IntPtr)stackName;
                }

                frameDesc.StructSize = (uint)sizeof(UgevrIl2CppFrameDescNative);
                frameDesc.AbiVersion = ExpectedAbiVersion;

                try
                {
                    fixed (UgevrIl2CppFrameDescNative* descPtr = &frameDesc)
                    fixed (UgevrIl2CppSubmissionNative* subPtr = &submission)
                    {
                        return (UgevrIl2CppAbiStatus)fnRenderStereoFrame(descPtr, subPtr);
                    }
                }
                finally
                {
                    frameDesc.RigRootName = savedRigPtr;
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppAbiStatus RetireFrameLease(ulong leaseToken)
        {
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                return (UgevrIl2CppAbiStatus)fnRetireFrameLease(leaseToken);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppAbiStatus Shutdown()
        {
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                return (UgevrIl2CppAbiStatus)fnShutdown();
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppAbiStatus ReadDiagnostics(out UgevrIl2CppDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(out Il2CppStereoRuntimeClient prev)) return UgevrIl2CppAbiStatus.NotInitialized;
            try
            {
                Action admittedHook = OnDiagnosticsAdmittedForTest;
                if (admittedHook != null) admittedHook();
                fixed (UgevrIl2CppDiagnosticsNative* p = &diagnostics)
                {
                    return (UgevrIl2CppAbiStatus)fnReadDiagnostics(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public void Dispose()
        {
            IntPtr handleToFree = IntPtr.Zero;
            lock (lifecycleLock)
            {
                if (disposed) return;
                disposed = true;
                while (true)
                {
                    int state = Volatile.Read(ref callState);
                    if (Interlocked.CompareExchange(ref callState, state | DisposedBit, state) == state)
                        break;
                }
                if (ReferenceEquals(currentCallClient, this))
                {
                    // Reentrant Dispose() from inside a native callback on this thread:
                    // reject future calls (DisposedBit set) without deadlocking on activeCalls,
                    // and keep the DLL handle and readonly export pointers intact so any
                    // concurrent already-admitted calls and the active native frame complete safely.
                    retainedLibraryForUnprovenLeases = true;
                    return;
                }
                while ((Volatile.Read(ref callState) & ~DisposedBit) > 0)
                {
                    Monitor.Wait(lifecycleLock);
                }
                handleToFree = libraryHandle;
            }

            if (handleToFree == IntPtr.Zero) return;

            // Attempt orderly shutdown; NEVER unload the native DLL if GPU leases remain active
            // or Shutdown() cannot complete cleanly (e.g. WrongThread / Busy / InFlightLeaseActive).
            UgevrIl2CppAbiStatus shutStatus = (UgevrIl2CppAbiStatus)fnShutdown();
            UgevrIl2CppDiagnosticsNative diag = default;
            diag.StructSize = (uint)sizeof(UgevrIl2CppDiagnosticsNative);
            diag.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppAbiStatus diagStatus = (UgevrIl2CppAbiStatus)fnReadDiagnostics(&diag);

            bool safeToUnload =
                shutStatus == UgevrIl2CppAbiStatus.Ok &&
                diagStatus == UgevrIl2CppAbiStatus.Ok &&
                diag.HasOutstandingLeases == 0 &&
                diag.Initialized == 0;

            lock (lifecycleLock)
            {
                if (safeToUnload)
                {
                    libraryHandle = IntPtr.Zero;
                }
                retainedLibraryForUnprovenLeases = !safeToUnload;
            }

            if (safeToUnload)
            {
                NativeLibrary.Free(handleToFree);
            }
        }
    }
}
