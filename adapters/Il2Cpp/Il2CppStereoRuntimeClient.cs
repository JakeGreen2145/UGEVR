using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Ugevr.Il2Cpp
{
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

    public enum Il2CppFoveatedRendering : uint
    {
        Off, Quality, Balanced, Performance
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public unsafe delegate void Il2CppScheduleEyeEvents(
        IntPtr user, IntPtr camera, uint eye, uint afterRender, UgevrIl2CppEyeEventsNative* events);

    public unsafe partial struct UgevrIl2CppPerformanceOptionsNative
    {
        public UgevrIl2CppPerformanceOptionsNative() { EyeScale = 1f; }

        public Il2CppFoveatedRendering FoveatedRenderingPreset
        {
            get => (Il2CppFoveatedRendering)FoveatedRendering;
            set => FoveatedRendering = (uint)value;
        }
    }

    public unsafe partial struct UgevrIl2CppSrpInfoNative
    {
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

    public unsafe partial struct UgevrIl2CppSubmissionNative
    {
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

    // Zero-allocation managed P/Invoke client for UgevrIl2CppStereoRuntime.dll.
    // Enforces strict ABI-version & struct-size checks, explicit RenderStereoFrame ->
    // RetireFrameLease GPU lease custody, quiescing retryable Shutdown(), and Dispose()
    // safety that never unloads the native DLL while GPU leases remain unretired or
    // another thread is inside ReadDiagnostics().
    public sealed unsafe class Il2CppStereoRuntimeClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppAbiStatus> lifetime;
        readonly Il2CppStereoRuntimeApi api;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion => ExpectedAbiVersion;
        public bool IsDisposed => lifetime.IsDisposePending;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppStereoRuntimeClient(string dllPath)
        {
            lifetime = NativeClientLifetime<UgevrIl2CppAbiStatus>.Load(
                dllPath, "UgevrIl2CppStereoRuntime.dll", ExpectedAbiVersion,
                static handle => new Il2CppStereoRuntimeApi(handle), out api,
                UgevrIl2CppAbiStatus.NotInitialized, UgevrIl2CppAbiStatus.ShuttingDown, UgevrIl2CppAbiStatus.Busy);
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
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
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
            return (UgevrIl2CppAbiStatus)api.Initialize(&p);
        }

        // Raw InitParams overload for explicit ABI/struct-size contract testing.
        public UgevrIl2CppAbiStatus InitializeRaw(ref UgevrIl2CppInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppInitParamsNative* p = &rawParams)
            {
                return (UgevrIl2CppAbiStatus)api.Initialize(p);
            }
        }

        public UgevrIl2CppAbiStatus PollSrp(out UgevrIl2CppSrpInfoNative info)
        {
            info = default;
            info.StructSize = (uint)sizeof(UgevrIl2CppSrpInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppSrpInfoNative* p = &info)
            {
                return (UgevrIl2CppAbiStatus)api.PollSrp(p);
            }
        }

        // Zero-allocation steady-state stereo render entry point.
        // Optional `rigRootName` (ASCII, <= 63 chars) is encoded onto the stack with 0 B heap allocation.
        public UgevrIl2CppAbiStatus RenderStereoFrame(
            ref UgevrIl2CppFrameDescNative frameDesc,
            out UgevrIl2CppSubmissionNative submission,
            string rigRootName = null)
            => RenderStereoFrame(ref frameDesc, out submission, null, null, rigRootName);

        // Scheduler calls are synchronous. Keep mesh arrays pinned for this
        // call. The scheduler attaches graphics events at the eye pass
        // boundaries and, after render, removes hooks and queues retirement.
        // The scheduler must handle failures internally and must never throw.
        public UgevrIl2CppAbiStatus RenderStereoFrame(
            ref UgevrIl2CppFrameDescNative frameDesc,
            out UgevrIl2CppSubmissionNative submission,
            UgevrIl2CppPerformanceOptionsNative? performance,
            Il2CppScheduleEyeEvents scheduleEye,
            string rigRootName = null)
        {
            submission = default;
            submission.StructSize = (uint)sizeof(UgevrIl2CppSubmissionNative);
            submission.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            if (performance.HasValue && api.RenderStereoFrameWithPerformance == null)
                return UgevrIl2CppAbiStatus.MissingCapabilities;
            var options = performance.GetValueOrDefault();
            options.StructSize = (uint)sizeof(UgevrIl2CppPerformanceOptionsNative);
            options.AbiVersion = ExpectedAbiVersion;
            if (performance.HasValue && scheduleEye != null)
                options.ScheduleEye = Marshal.GetFunctionPointerForDelegate(scheduleEye);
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
                    return performance.HasValue
                        ? (UgevrIl2CppAbiStatus)api.RenderStereoFrameWithPerformance(descPtr, &options, subPtr)
                        : (UgevrIl2CppAbiStatus)api.RenderStereoFrame(descPtr, subPtr);
                }
            }
            finally
            {
                frameDesc.RigRootName = savedRigPtr;
                GC.KeepAlive(scheduleEye);
            }
        }

        public UgevrIl2CppAbiStatus RetireFrameLease(ulong leaseToken)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppAbiStatus)api.RetireFrameLease(leaseToken);
        }

        public UgevrIl2CppAbiStatus Shutdown()
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return api.Stop();
        }

        public UgevrIl2CppAbiStatus ReadDiagnostics(out UgevrIl2CppDiagnosticsNative diagnostics) =>
            lifetime.ReadDiagnostics(api, out diagnostics, OnDiagnosticsAdmittedForTest);

        public void Dispose() => lifetime.ClosePermanently(CanRelease);

        bool CanRelease()
        {
            var shutStatus = api.Stop();
            var diag = api.EmptyDiagnostics;
            var diagStatus = api.Query(ref diag);
            return shutStatus == UgevrIl2CppAbiStatus.Ok &&
                diagStatus == UgevrIl2CppAbiStatus.Ok &&
                diag.HasOutstandingLeases == 0 &&
                diag.Initialized == 0;
        }
    }
}
