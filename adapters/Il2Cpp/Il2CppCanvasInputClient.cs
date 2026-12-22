using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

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

        [ThreadStatic]
        static Il2CppCanvasInputClient currentCallClient;

        readonly object lifecycleLock = new object();
        IntPtr libraryHandle;
        bool disposed;
        bool retainedLibraryForPendingState;
        int activeCalls;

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
        public bool IsDisposed { get { lock (lifecycleLock) return disposed; } }
        public bool RetainedNativeLibraryOnDispose { get { lock (lifecycleLock) return retainedLibraryForPendingState; } }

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
                libraryHandle = handle;
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        bool TryEnterCall(out Il2CppCanvasInputClient previousClient)
        {
            previousClient = currentCallClient;
            lock (lifecycleLock)
            {
                if (disposed || libraryHandle == IntPtr.Zero) return false;
                activeCalls++;
            }
            currentCallClient = this;
            return true;
        }

        void ExitCall(Il2CppCanvasInputClient previousClient)
        {
            currentCallClient = previousClient;
            lock (lifecycleLock)
            {
                activeCalls--;
                if (activeCalls == 0 && disposed)
                {
                    Monitor.PulseAll(lifecycleLock);
                }
            }
        }

        public UgevrIl2CppCIStatus Initialize(
            IntPtr gameAssemblyModule,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                UgevrIl2CppCIInitParamsNative p = default;
                p.StructSize = (uint)sizeof(UgevrIl2CppCIInitParamsNative);
                p.AbiVersion = ExpectedAbiVersion;
                p.GameAssemblyModule = gameAssemblyModule;
                p.MarshalObject = marshalObject;
                p.MarshalUser = marshalUser;
                return (UgevrIl2CppCIStatus)fnInitialize(&p);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus InitializeRaw(ref UgevrIl2CppCIInitParamsNative rawParams)
        {
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                fixed (UgevrIl2CppCIInitParamsNative* p = &rawParams)
                {
                    return (UgevrIl2CppCIStatus)fnInitialize(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus Shutdown()
        {
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                return (UgevrIl2CppCIStatus)fnShutdown();
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ReadDiagnostics(out UgevrIl2CppCIDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppCIDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                Action admittedHook = OnDiagnosticsAdmittedForTest;
                if (admittedHook != null) admittedHook();
                fixed (UgevrIl2CppCIDiagnosticsNative* p = &diagnostics)
                {
                    return (UgevrIl2CppCIStatus)fnReadDiagnostics(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus InspectCanvas(IntPtr canvasObject, out UgevrIl2CppCICanvasInfoNative info)
        {
            info = default;
            info.StructSize = (uint)sizeof(UgevrIl2CppCICanvasInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                fixed (UgevrIl2CppCICanvasInfoNative* p = &info)
                {
                    return (UgevrIl2CppCIStatus)fnInspectCanvas(canvasObject, p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ConvertOverlayToCamera(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance = 0.0f)
        {
            if (canvasObject == IntPtr.Zero || uiCameraObject == IntPtr.Zero)
                return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                return (UgevrIl2CppCIStatus)fnConvertOverlayToCamera(canvasObject, uiCameraObject, optionalPlaneDistance);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus RestoreCanvas(IntPtr canvasObject, out bool skippedDestroyedCamera)
        {
            skippedDestroyedCamera = false;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                byte skipped = 0;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnRestoreCanvas(canvasObject, &skipped);
                skippedDestroyedCamera = (skipped != 0);
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppCIRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                fixed (UgevrIl2CppCIRestoreSummaryNative* p = &summary)
                {
                    return (UgevrIl2CppCIStatus)fnRestoreAllCanvases(p);
                }
            }
            finally
            {
                ExitCall(prev);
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

            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                float v = 0.0f;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetAxisRaw(stackName, &v);
                if (st == UgevrIl2CppCIStatus.Ok) value = v;
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus GetKeyInt(int keyCode, out bool pressed)
        {
            pressed = false;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                byte raw = 0;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetKeyInt(keyCode, &raw);
                if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus GetMouseButton(int button, out bool pressed)
        {
            pressed = false;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                byte raw = 0;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetMouseButton(button, &raw);
                if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus GetMousePosition(out UgevrIl2CppCIVec3Native position)
        {
            position = default;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                fixed (UgevrIl2CppCIVec3Native* p = &position)
                {
                    return (UgevrIl2CppCIStatus)fnGetMousePosition(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ResetInputAxes()
        {
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                return (UgevrIl2CppCIStatus)fnResetInputAxes();
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ProbeJoystickCount(out uint count)
        {
            count = 0u;
            if (!TryEnterCall(out Il2CppCanvasInputClient prev)) return UgevrIl2CppCIStatus.NotInitialized;
            try
            {
                uint c = 0u;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnProbeJoystickCount(&c);
                if (st == UgevrIl2CppCIStatus.Ok) count = c;
                return st;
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
                if (ReferenceEquals(currentCallClient, this))
                {
                    // Reentrant Dispose() from inside a native callback on this thread:
                    // reject future calls without deadlocking on activeCalls, and keep the
                    // DLL handle and readonly export pointers intact so admitted calls complete safely.
                    retainedLibraryForPendingState = true;
                    return;
                }
                while (activeCalls > 0)
                {
                    Monitor.Wait(lifecycleLock);
                }
                handleToFree = libraryHandle;
            }

            if (handleToFree == IntPtr.Zero) return;

            // Attempt orderly shutdown; NEVER unload the native DLL if canvas restores remain
            // pending or Shutdown() fails (e.g. MutationVerificationFailed / WrongThread / Busy).
            UgevrIl2CppCIStatus shutStatus = (UgevrIl2CppCIStatus)fnShutdown();
            UgevrIl2CppCIDiagnosticsNative diag = default;
            diag.StructSize = (uint)sizeof(UgevrIl2CppCIDiagnosticsNative);
            diag.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppCIStatus diagStatus = (UgevrIl2CppCIStatus)fnReadDiagnostics(&diag);

            bool safeToUnload =
                shutStatus == UgevrIl2CppCIStatus.Ok &&
                diagStatus == UgevrIl2CppCIStatus.Ok &&
                diag.Initialized == 0 &&
                diag.AdaptedCanvasCount == 0;

            lock (lifecycleLock)
            {
                if (safeToUnload)
                {
                    libraryHandle = IntPtr.Zero;
                }
                retainedLibraryForPendingState = !safeToUnload;
            }

            if (safeToUnload)
            {
                NativeLibrary.Free(handleToFree);
            }
        }
    }
}
