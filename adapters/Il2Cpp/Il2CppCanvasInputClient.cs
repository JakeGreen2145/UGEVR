using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppCIStatus : int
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
        InvalidObjectType = 10,
        DestroyedObject = 11,
        ReadFault = 12,
        NotOverlayCanvas = 13,
        NotRootCanvas = 14,
        UnmarshalledCamera = 15,
        CapacityReached = 16,
        MutationVerificationFailed = 17,
        NotAdapted = 18,
        AllocationFailed = 19,
        OutOfMemory = 20,
        InternalError = 21,
        Busy = 22
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public IntPtr MarshalObject;
        public IntPtr MarshalUser;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIVec3Native
    {
        public float X;
        public float Y;
        public float Z;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppCICanvasInfoNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public int RenderMode;
        public float PlaneDistance;
        public IntPtr ManagedObject;
        public IntPtr NativePtr;
        public IntPtr WorldCameraManaged;
        public IntPtr WorldCameraNativePtr;
        public byte IsRootCanvas;
        public byte IsActiveAndEnabled;
        public byte HasRenderMode;
        public byte HasWorldCamera;
        public byte HasPlaneDistance;
        public byte HasIsRootCanvas;
        public byte HasIsActiveAndEnabled;
        public byte IsCurrentlyAdapted;
        public fixed byte Name[64];

        public string ReadName()
        {
            fixed (byte* p = Name)
            {
                int len = 0;
                while (len < 64 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIRestoreSummaryNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint AttemptedCount;
        public uint RestoredCount;
        public uint SkippedDestroyedCanvases;
        public uint SkippedDestroyedCameras;
        public uint FaultCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint CanvasAbiMode;
        public uint InputAbiMode;
        public uint AdaptedCanvasCount;
        public uint CanvasResolvedIcallCount;
        public uint InputResolvedIcallCount;
        public uint CachedAxisCount;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasCanvasDiscovery;
        public byte HasInputBridge;
        public byte SupportsOverlayAdaptation;
        public byte HasGetAxisRaw;
        public byte HasGetKeyInt;
        public byte HasGetMouseButton;
        public byte HasGetMousePosition;
        public byte HasResetInputAxes;
        public byte HasGetJoystickNames;
        public byte Reserved;
        public ulong CanvasTotalInspections;
        public ulong CanvasTotalAdaptations;
        public ulong CanvasTotalRestorations;
        public ulong CanvasRollbackFailures;
        public ulong CanvasDestroyedSkips;
        public ulong CanvasReadFaults;
        public ulong InputAxisCacheHits;
        public ulong InputAxisCacheMisses;
        public ulong InputSehFaults;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppCanvasInput.dll.
    // Binds all 14 UgevrIl2CppCI_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with strict ABI-version & struct-size checks, retryable quiescing Shutdown(), and
    // reentrant/concurrent Dispose() safety that never clears export pointers or frees the
    // native DLL while admitted calls are active or canvas restores remain pending.
    public sealed unsafe class Il2CppCanvasInputClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppCIStatus> lifetime;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppCICanvasInfoNative*, int> fnInspectCanvas;
        readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr, float, int> fnConvertOverlayToCamera;
        readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, int> fnRestoreCanvas;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIRestoreSummaryNative*, int> fnRestoreAllCanvases;
        readonly delegate* unmanaged[Cdecl]<byte*, float*, int> fnGetAxisRaw;
        readonly delegate* unmanaged[Cdecl]<int, byte*, int> fnGetKeyInt;
        readonly delegate* unmanaged[Cdecl]<int, byte*, int> fnGetMouseButton;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIVec3Native*, int> fnGetMousePosition;
        readonly delegate* unmanaged[Cdecl]<int> fnResetInputAxes;
        readonly delegate* unmanaged[Cdecl]<uint*, int> fnProbeJoystickCount;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppCanvasInputClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_Initialize");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ReadDiagnostics");
                fnInspectCanvas = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppCICanvasInfoNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_InspectCanvas");
                fnConvertOverlayToCamera = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, float, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ConvertOverlayToCamera");
                fnRestoreCanvas = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_RestoreCanvas");
                fnRestoreAllCanvases = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIRestoreSummaryNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_RestoreAllCanvases");
                fnGetAxisRaw = (delegate* unmanaged[Cdecl]<byte*, float*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetAxisRaw");
                fnGetKeyInt = (delegate* unmanaged[Cdecl]<int, byte*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetKeyInt");
                fnGetMouseButton = (delegate* unmanaged[Cdecl]<int, byte*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetMouseButton");
                fnGetMousePosition = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIVec3Native*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetMousePosition");
                fnResetInputAxes = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ResetInputAxes");
                fnProbeJoystickCount = (delegate* unmanaged[Cdecl]<uint*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ProbeJoystickCount");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppCanvasInput.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
                }

                LoadedAbiVersion = ver;
                lifetime = new NativeClientLifetime<UgevrIl2CppCIStatus>(handle,
                    UgevrIl2CppCIStatus.NotInitialized, UgevrIl2CppCIStatus.ShuttingDown, UgevrIl2CppCIStatus.Busy);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        public UgevrIl2CppCIStatus Initialize(
            IntPtr gameAssemblyModule,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            UgevrIl2CppCIInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppCIInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.MarshalObject = marshalObject;
            p.MarshalUser = marshalUser;
            return (UgevrIl2CppCIStatus)fnInitialize(&p);
        }

        public UgevrIl2CppCIStatus InitializeRaw(ref UgevrIl2CppCIInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppCIInitParamsNative* p = &rawParams)
            {
                return (UgevrIl2CppCIStatus)fnInitialize(p);
            }
        }

        public UgevrIl2CppCIStatus Shutdown()
        {
            using (var call = lifetime.Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                var status = (UgevrIl2CppCIStatus)fnShutdown();
                if (status != UgevrIl2CppCIStatus.Ok || !IsDisposePending) return status;
                UgevrIl2CppCIDiagnosticsNative diag = default;
                diag.StructSize = (uint)sizeof(UgevrIl2CppCIDiagnosticsNative);
                diag.AbiVersion = ExpectedAbiVersion;
                var diagnosticsStatus = (UgevrIl2CppCIStatus)fnReadDiagnostics(&diag);
                if (diagnosticsStatus != UgevrIl2CppCIStatus.Ok ||
                    diag.Initialized != 0 ||
                    diag.AdaptedCanvasCount != 0) return status;
            }
            lifetime.Unload();
            return UgevrIl2CppCIStatus.Ok;
        }

        public UgevrIl2CppCIStatus ReadDiagnostics(out UgevrIl2CppCIDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppCIDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            Action admittedHook = OnDiagnosticsAdmittedForTest;
            if (admittedHook != null) admittedHook();
            fixed (UgevrIl2CppCIDiagnosticsNative* p = &diagnostics)
            {
                return (UgevrIl2CppCIStatus)fnReadDiagnostics(p);
            }
        }

        public UgevrIl2CppCIStatus InspectCanvas(IntPtr canvasObject, out UgevrIl2CppCICanvasInfoNative info)
        {
            info = default;
            info.StructSize = (uint)sizeof(UgevrIl2CppCICanvasInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppCICanvasInfoNative* p = &info)
            {
                return (UgevrIl2CppCIStatus)fnInspectCanvas(canvasObject, p);
            }
        }

        public UgevrIl2CppCIStatus ConvertOverlayToCamera(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance = 0.0f)
        {
            if (canvasObject == IntPtr.Zero || uiCameraObject == IntPtr.Zero)
                return UgevrIl2CppCIStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppCIStatus)fnConvertOverlayToCamera(canvasObject, uiCameraObject, optionalPlaneDistance);
        }

        public UgevrIl2CppCIStatus RestoreCanvas(IntPtr canvasObject, out bool skippedDestroyedCamera)
        {
            skippedDestroyedCamera = false;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            byte skipped = 0;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnRestoreCanvas(canvasObject, &skipped);
            skippedDestroyedCamera = (skipped != 0);
            return st;
        }

        public UgevrIl2CppCIStatus RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppCIRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppCIRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppCIStatus)fnRestoreAllCanvases(p);
            }
        }

        // Zero-allocation ASCII axis reader (encodes <= 63 ASCII chars onto stackalloc).
        public UgevrIl2CppCIStatus GetAxisRaw(string axisName, out float value)
        {
            value = 0.0f;
            if (string.IsNullOrEmpty(axisName) || axisName.Length > 63)
                return UgevrIl2CppCIStatus.InvalidArgument;

            byte* stackName = stackalloc byte[64];
            for (int i = 0; i < axisName.Length; i++)
            {
                char ch = axisName[i];
                if (ch < 0x20 || ch > 0x7E) return UgevrIl2CppCIStatus.InvalidArgument;
                stackName[i] = (byte)ch;
            }
            stackName[axisName.Length] = 0;

            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            float v = 0.0f;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetAxisRaw(stackName, &v);
            if (st == UgevrIl2CppCIStatus.Ok) value = v;
            return st;
        }

        public UgevrIl2CppCIStatus GetKeyInt(int keyCode, out bool pressed)
        {
            pressed = false;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            byte raw = 0;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetKeyInt(keyCode, &raw);
            if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
            return st;
        }

        public UgevrIl2CppCIStatus GetMouseButton(int button, out bool pressed)
        {
            pressed = false;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            byte raw = 0;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetMouseButton(button, &raw);
            if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
            return st;
        }

        public UgevrIl2CppCIStatus GetMousePosition(out UgevrIl2CppCIVec3Native position)
        {
            position = default;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppCIVec3Native* p = &position)
            {
                return (UgevrIl2CppCIStatus)fnGetMousePosition(p);
            }
        }

        public UgevrIl2CppCIStatus ResetInputAxes()
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppCIStatus)fnResetInputAxes();
        }

        public UgevrIl2CppCIStatus ProbeJoystickCount(out uint count)
        {
            count = 0u;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            uint c = 0u;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnProbeJoystickCount(&c);
            if (st == UgevrIl2CppCIStatus.Ok) count = c;
            return st;
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}
