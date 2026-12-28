using System;
using System.Text;

namespace Ugevr.Il2Cpp
{
    public unsafe partial struct UgevrIl2CppCICanvasInfoNative
    {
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

    // Zero-allocation managed P/Invoke client for UgevrIl2CppCanvasInput.dll.
    // Binds all 14 UgevrIl2CppCI_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with strict ABI-version & struct-size checks, retryable quiescing Shutdown(), and
    // reentrant/concurrent Dispose() safety that never clears export pointers or frees the
    // native DLL while admitted calls are active or canvas restores remain pending.
    public sealed unsafe class Il2CppCanvasInputClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppCIStatus> lifetime;

        readonly Il2CppCanvasInputApi api;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion => ExpectedAbiVersion;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppCanvasInputClient(string dllPath)
        {
            lifetime = NativeClientLifetime<UgevrIl2CppCIStatus>.Load(
                dllPath, Il2CppModules.CanvasInputDllFileName, ExpectedAbiVersion,
                static handle => new Il2CppCanvasInputApi(handle), out api,
                UgevrIl2CppCIStatus.NotInitialized, UgevrIl2CppCIStatus.ShuttingDown, UgevrIl2CppCIStatus.Busy);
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
            return (UgevrIl2CppCIStatus)api.Initialize(&p);
        }

        public UgevrIl2CppCIStatus InitializeRaw(ref UgevrIl2CppCIInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppCIInitParamsNative* p = &rawParams)
            {
                return (UgevrIl2CppCIStatus)api.Initialize(p);
            }
        }

        public UgevrIl2CppCIStatus Shutdown() =>
            lifetime.Shutdown(api, static (UgevrIl2CppCIDiagnosticsNative diag) =>
                diag.Initialized == 0 && diag.AdaptedCanvasCount == 0);

        public UgevrIl2CppCIStatus ReadDiagnostics(out UgevrIl2CppCIDiagnosticsNative diagnostics) =>
            lifetime.ReadDiagnostics(api, out diagnostics, OnDiagnosticsAdmittedForTest);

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
                return (UgevrIl2CppCIStatus)api.InspectCanvas(canvasObject, p);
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
            return (UgevrIl2CppCIStatus)api.ConvertOverlayToCamera(canvasObject, uiCameraObject, optionalPlaneDistance);
        }

        public UgevrIl2CppCIStatus RestoreCanvas(IntPtr canvasObject, out bool skippedDestroyedCamera)
        {
            skippedDestroyedCamera = false;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            byte skipped = 0;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)api.RestoreCanvas(canvasObject, &skipped);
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
                return (UgevrIl2CppCIStatus)api.RestoreAllCanvases(p);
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
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)api.GetAxisRaw(stackName, &v);
            if (st == UgevrIl2CppCIStatus.Ok) value = v;
            return st;
        }

        public UgevrIl2CppCIStatus GetKeyInt(int keyCode, out bool pressed)
        {
            pressed = false;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            byte raw = 0;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)api.GetKeyInt(keyCode, &raw);
            if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
            return st;
        }

        public UgevrIl2CppCIStatus GetMouseButton(int button, out bool pressed)
        {
            pressed = false;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            byte raw = 0;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)api.GetMouseButton(button, &raw);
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
                return (UgevrIl2CppCIStatus)api.GetMousePosition(p);
            }
        }

        public UgevrIl2CppCIStatus ResetInputAxes()
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppCIStatus)api.ResetInputAxes();
        }

        public UgevrIl2CppCIStatus ProbeJoystickCount(out uint count)
        {
            count = 0u;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            uint c = 0u;
            UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)api.ProbeJoystickCount(&c);
            if (st == UgevrIl2CppCIStatus.Ok) count = c;
            return st;
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}
