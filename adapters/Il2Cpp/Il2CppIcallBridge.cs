using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum Il2CppStatus
    {
        Ok = 0,
        NotBound = 1,
        AlreadyBound = 2,
        Drained = 3,
        WrongThread = 4,
        InvalidArgument = 5,
        InvalidValue = 6,
        UnsupportedUnityVersion = 7,
        ExportMissing = 8,
        SymbolUnavailable = 9,
        DestroyedObject = 10,
        AbiMismatch = 11,
        Busy = 12
    }

    public enum Il2CppUnityAbiTier : uint
    {
        Unknown = 0,
        Unsupported = 1,
        Unity2018To2023 = 2,
        Unity6000Marshalled = 3
    }

    public enum Il2CppResolutionSource : byte
    {
        Missing = 0,
        DirectIcall = 1,
        AlternateIcall = 2,
        MarshalledIcall = 3,
        Fallback = 4
    }

    [Flags]
    public enum Il2CppCapabilities : ulong
    {
        None = 0,
        CameraPose = 1UL << 0,
        CameraLocalPose = 1UL << 1,
        CameraMatrices = 1UL << 2,
        CameraRender = 1UL << 3,
        CameraDiscovery = 1UL << 4,
        RenderTexture = 1UL << 5,
        CoreStereo = CameraPose | CameraMatrices | CameraRender | RenderTexture
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Il2CppVec3
    {
        public float X;
        public float Y;
        public float Z;

        public Il2CppVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Il2CppQuat
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public Il2CppQuat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Il2CppRect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;

        public Il2CppRect(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct Il2CppMat4
    {
        public fixed float M[16];
    }

    public enum Il2CppCameraMatrixRestoreMode
    {
        Unspecified = 0,
        ResetToAutomatic = 1,
        RestoreCapturedMatrix = 2
    }

    // The direct target driver and pooled session must reject invalid stereo
    // requests before invoking a camera callback or touching either target.
    internal static class Il2CppStereoPreflight
    {
        static bool Supported(Il2CppCameraMatrixRestoreMode mode) =>
            mode == Il2CppCameraMatrixRestoreMode.ResetToAutomatic ||
            mode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix;

        internal static Il2CppStatus Validate(
            Il2CppCameraMatrixRestoreMode view, Il2CppCameraMatrixRestoreMode projection,
            in Il2CppMat4 leftView, in Il2CppMat4 leftProjection,
            in Il2CppMat4 rightView, in Il2CppMat4 rightProjection)
        {
            if (!Supported(view) || !Supported(projection)) return Il2CppStatus.InvalidArgument;
            return Il2CppIcallClient.IsFinite(leftView) && Il2CppIcallClient.IsFinite(leftProjection) &&
                   Il2CppIcallClient.IsFinite(rightView) && Il2CppIcallClient.IsFinite(rightProjection)
                ? Il2CppStatus.Ok : Il2CppStatus.InvalidValue;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct Il2CppUnityVersionNative
    {
        public uint Major;
        public uint Minor;
        public uint Patch;
        public uint Build;
        public byte ReleaseType;
        public fixed byte Reserved[3];
        public fixed byte Raw[32];

        public string ReadRaw()
        {
            fixed (byte* p = Raw)
            {
                int len = 0;
                while (len < 32 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct Il2CppBridgeDiagnosticsNative
    {
        public uint Size;
        public uint Version;
        public Il2CppUnityVersionNative UnityVersion;
        public uint AbiTier;
        public uint OwnerThreadId;
        public uint ResolvedCount;
        public uint DirectIcallCount;
        public uint AlternateIcallCount;
        public uint MarshalledIcallCount;
        public uint FallbackCount;
        public uint MissingCount;
        public uint Reserved;
        public ulong Capabilities;
        public fixed byte Sources[(int)Il2CppSymbolId.Count];
        public byte Bound;
        public byte Drained;
        public fixed byte Padding[5];
    }

    public readonly struct UnityVersionInfo
    {
        public uint Major { get; }
        public uint Minor { get; }
        public uint Patch { get; }
        public uint Build { get; }
        public char ReleaseType { get; }
        public string Raw { get; }

        public UnityVersionInfo(uint major, uint minor, uint patch, uint build, char releaseType, string raw)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Build = build;
            ReleaseType = releaseType;
            Raw = raw ?? string.Empty;
        }

        public static bool TryParse(string text, out UnityVersionInfo version)
        {
            version = default;
            if (string.IsNullOrEmpty(text) || text.Length >= 32) return false;
            int idx = 0;
            if (!ReadUint(text, ref idx, out uint major) || !Consume(text, ref idx, '.')) return false;
            if (!ReadUint(text, ref idx, out uint minor) || !Consume(text, ref idx, '.')) return false;
            if (!ReadUint(text, ref idx, out uint patch)) return false;

            char releaseType = '\0';
            uint build = 0;
            if (idx < text.Length)
            {
                char ch = text[idx];
                if (ch == 'f' || ch == 'p' || ch == 'b' || ch == 'a' || ch == 'c')
                {
                    releaseType = ch;
                    idx++;
                    if (!ReadUint(text, ref idx, out build)) return false;
                }
                else if (ch == '.')
                {
                    idx++;
                    if (!ReadUint(text, ref idx, out build)) return false;
                }
                else
                {
                    return false;
                }
            }
            if (idx != text.Length) return false;

            version = new UnityVersionInfo(major, minor, patch, build, releaseType, text);
            return true;
        }

        public static Il2CppUnityAbiTier ClassifyAbi(UnityVersionInfo version)
        {
            if (version.Major >= 2018 && version.Major <= 2023)
            {
                if (version.Major == 2018 && version.Minor < 2) return Il2CppUnityAbiTier.Unsupported;
                return Il2CppUnityAbiTier.Unity2018To2023;
            }
            if (version.Major >= 6000 && version.Major < 7000)
            {
                return Il2CppUnityAbiTier.Unity6000Marshalled;
            }
            return Il2CppUnityAbiTier.Unsupported;
        }

        static bool Consume(string text, ref int idx, char expected)
        {
            if (idx >= text.Length || text[idx] != expected) return false;
            idx++;
            return true;
        }

        static bool ReadUint(string text, ref int idx, out uint value)
        {
            value = 0;
            if (idx >= text.Length || text[idx] < '0' || text[idx] > '9') return false;
            ulong acc = 0;
            int digits = 0;
            while (idx < text.Length && text[idx] >= '0' && text[idx] <= '9')
            {
                acc = acc * 10 + (ulong)(text[idx] - '0');
                if (acc > 999999UL || ++digits > 6) return false;
                idx++;
            }
            value = (uint)acc;
            return true;
        }
    }

    public sealed class Il2CppBridgeSnapshot
    {
        public UnityVersionInfo UnityVersion { get; }
        public Il2CppUnityAbiTier AbiTier { get; }
        public uint OwnerThreadId { get; }
        public uint ResolvedCount { get; }
        public uint DirectIcallCount { get; }
        public uint AlternateIcallCount { get; }
        public uint MarshalledIcallCount { get; }
        public uint FallbackCount { get; }
        public uint MissingCount { get; }
        public Il2CppCapabilities Capabilities { get; }
        public Il2CppResolutionSource[] Sources { get; }
        public bool Bound { get; }
        public bool Drained { get; }

        public bool HasCoreStereo => (Capabilities & Il2CppCapabilities.CoreStereo) == Il2CppCapabilities.CoreStereo;

        public Il2CppBridgeSnapshot(
            UnityVersionInfo unityVersion,
            Il2CppUnityAbiTier abiTier,
            uint ownerThreadId,
            uint resolvedCount,
            uint directIcallCount,
            uint alternateIcallCount,
            uint marshalledIcallCount,
            uint fallbackCount,
            uint missingCount,
            Il2CppCapabilities capabilities,
            Il2CppResolutionSource[] sources,
            bool bound,
            bool drained)
        {
            UnityVersion = unityVersion;
            AbiTier = abiTier;
            OwnerThreadId = ownerThreadId;
            ResolvedCount = resolvedCount;
            DirectIcallCount = directIcallCount;
            AlternateIcallCount = alternateIcallCount;
            MarshalledIcallCount = marshalledIcallCount;
            FallbackCount = fallbackCount;
            MissingCount = missingCount;
            Capabilities = capabilities;
            Sources = sources;
            Bound = bound;
            Drained = drained;
        }

        public static unsafe Il2CppBridgeSnapshot FromNative(Il2CppBridgeDiagnosticsNative native)
        {
            var raw = native.UnityVersion.ReadRaw();
            var version = new UnityVersionInfo(
                native.UnityVersion.Major,
                native.UnityVersion.Minor,
                native.UnityVersion.Patch,
                native.UnityVersion.Build,
                (char)native.UnityVersion.ReleaseType,
                raw);
            var sources = new Il2CppResolutionSource[(int)Il2CppSymbolId.Count];
            for (int i = 0; i < sources.Length; i++)
                sources[i] = (Il2CppResolutionSource)native.Sources[i];
            return new Il2CppBridgeSnapshot(
                version,
                (Il2CppUnityAbiTier)native.AbiTier,
                native.OwnerThreadId,
                native.ResolvedCount,
                native.DirectIcallCount,
                native.AlternateIcallCount,
                native.MarshalledIcallCount,
                native.FallbackCount,
                native.MissingCount,
                (Il2CppCapabilities)native.Capabilities,
                sources,
                native.Bound != 0,
                native.Drained != 0);
        }
    }

    // This public subset of the native catalog defines both the transport
    // and the typed Il2CppManagedFallbacks properties generated by Bindings.targets.
    public interface IIl2CppIcallTransport : IDisposable
    {
        Il2CppStatus BindModule(IntPtr gameAssemblyModule, string unityVersionOverride);
        Il2CppStatus Drain();
        Il2CppStatus ReadDiagnostics(out Il2CppBridgeDiagnosticsNative diagnostics);
        Il2CppStatus ComponentGetTransform(IntPtr component, out IntPtr transform);
        Il2CppStatus CameraGetMain(out IntPtr camera);
        Il2CppStatus CameraGetTargetTexture(IntPtr camera, out IntPtr texture);
        Il2CppStatus CameraSetTargetTexture(IntPtr camera, IntPtr texture);
        Il2CppStatus CameraGetProjectionMatrix(IntPtr camera, out Il2CppMat4 matrix);
        Il2CppStatus CameraSetProjectionMatrix(IntPtr camera, in Il2CppMat4 matrix);
        Il2CppStatus CameraResetProjectionMatrix(IntPtr camera);
        Il2CppStatus CameraGetWorldToCameraMatrix(IntPtr camera, out Il2CppMat4 matrix);
        Il2CppStatus CameraSetWorldToCameraMatrix(IntPtr camera, in Il2CppMat4 matrix);
        Il2CppStatus CameraResetWorldToCameraMatrix(IntPtr camera);
        Il2CppStatus CameraGetFieldOfView(IntPtr camera, out float fov);
        Il2CppStatus CameraSetFieldOfView(IntPtr camera, float fov);
        Il2CppStatus CameraGetNearClipPlane(IntPtr camera, out float nearClip);
        Il2CppStatus CameraGetFarClipPlane(IntPtr camera, out float farClip);
        Il2CppStatus CameraRender(IntPtr camera);
        Il2CppStatus TransformGetPosition(IntPtr transform, out Il2CppVec3 position);
        Il2CppStatus TransformSetPosition(IntPtr transform, in Il2CppVec3 position);
        Il2CppStatus TransformGetRotation(IntPtr transform, out Il2CppQuat rotation);
        Il2CppStatus TransformSetRotation(IntPtr transform, in Il2CppQuat rotation);
        Il2CppStatus RenderTextureCreate(IntPtr renderTexture, out bool created);
        Il2CppStatus RenderTextureRelease(IntPtr renderTexture);
        Il2CppStatus RenderTextureIsCreated(IntPtr renderTexture, out bool created);
        Il2CppStatus TextureGetNativeTexturePtr(IntPtr texture, out IntPtr nativePtr);
        Il2CppStatus TextureGetWidth(IntPtr texture, out int width);
        Il2CppStatus TextureGetHeight(IntPtr texture, out int height);
    }

    // Bindings.targets generates the guarded engine calls and Il2CppSymbolId
    // from the same method list as the native bridge and its fallback table.
    public sealed partial class NativeIl2CppIcallTransport : IIl2CppIcallTransport
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus BindModuleFn(
            IntPtr module,
            [MarshalAs(UnmanagedType.LPStr)] string versionOverride,
            IntPtr fallbacks,
            IntPtr unmarshall,
            IntPtr marshal,
            IntPtr user);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus DrainFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ReadDiagFn(out Il2CppBridgeDiagnosticsNative diag, uint size);

        readonly NativeClientLifetime<Il2CppStatus> lifetime;
        readonly EngineCalls calls;

        readonly partial struct EngineCalls : INativeStartup<Il2CppStatus, (IntPtr Module, string Version)>, INativeModule<Il2CppStatus>
        {
            static T Load<T>(IntPtr library, string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

            public Il2CppStatus Start(ref (IntPtr Module, string Version) request) =>
                bind(request.Module, request.Version, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            public Il2CppStatus Stop() => drain();
        }

        public NativeIl2CppIcallTransport(string bridgeDllPath)
        {
            lifetime = NativeClientLifetime<Il2CppStatus>.Load(bridgeDllPath, static handle => new EngineCalls(handle),
                out calls, Il2CppStatus.Drained, Il2CppStatus.Drained, Il2CppStatus.Busy);
        }

        public Il2CppStatus BindModule(IntPtr gameAssemblyModule, string unityVersionOverride)
        {
            var request = (gameAssemblyModule, unityVersionOverride);
            return lifetime.Initialize(calls, ref request);
        }

        NativeClientLifetime<Il2CppStatus>.Call EnterEngineCall()
        {
            if (!lifetime.OwnsSession && !lifetime.Drained && !lifetime.IsDisposePending)
                return new NativeClientLifetime<Il2CppStatus>.Call(Il2CppStatus.NotBound);
            return lifetime.Enter();
        }

        public Il2CppStatus Drain() => lifetime.IsDisposed ? Il2CppStatus.Ok : lifetime.Shutdown(calls, terminal: true);

        public unsafe Il2CppStatus ReadDiagnostics(out Il2CppBridgeDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            using var call = lifetime.EnterLibrary();
            if (!call.Admitted) return call.Rejection;
            return calls.ReadDiagnostics(out diagnostics, (uint)sizeof(Il2CppBridgeDiagnosticsNative));
        }

        internal void CheckDisposal()
        {
            // A render callback cannot wait for diagnostics or drain its own stack.
            if (lifetime.OwnsSession && NativeClientLifetime<Il2CppStatus>.InNativeCall)
                throw new InvalidOperationException("Retry disposal after the native callback returns.");
        }

        public void Dispose()
        {
            CheckDisposal();
            if (!lifetime.RequestDisposal()) return;
            var status = Drain();
            if (status != Il2CppStatus.Ok)
                throw new InvalidOperationException("Cannot unload native bridge while active or off the owner thread: " + status);
        }
    }

    public sealed partial class Il2CppIcallClient : IDisposable
    {
        readonly object lifecycleGate = new object();
        readonly IIl2CppIcallTransport transport;
        readonly Il2CppManagedFallbacks fallbacks;
        readonly int ownerThreadId;
        int activeDiagCalls;
        volatile bool disposed;

        public Il2CppIcallClient(IIl2CppIcallTransport transport, Il2CppManagedFallbacks fallbacks = null)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            this.fallbacks = fallbacks;
            ownerThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        Il2CppStatus CheckThread()
        {
            if (disposed) return Il2CppStatus.Drained;
            if (Thread.CurrentThread.ManagedThreadId != ownerThreadId) return Il2CppStatus.WrongThread;
            return Il2CppStatus.Ok;
        }

        public Il2CppStatus BindModule(IntPtr gameAssemblyModule, string unityVersionOverride = null)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (!string.IsNullOrEmpty(unityVersionOverride))
            {
                if (!UnityVersionInfo.TryParse(unityVersionOverride, out var parsed) ||
                    UnityVersionInfo.ClassifyAbi(parsed) == Il2CppUnityAbiTier.Unsupported)
                {
                    return Il2CppStatus.UnsupportedUnityVersion;
                }
            }
            return transport.BindModule(gameAssemblyModule, unityVersionOverride);
        }

        public Il2CppStatus TryReadDiagnostics(out Il2CppBridgeSnapshot snapshot)
        {
            snapshot = null;
            lock (lifecycleGate)
            {
                if (disposed) return Il2CppStatus.Drained;
                activeDiagCalls++;
            }
            try
            {
                var status = transport.ReadDiagnostics(out var native);
                if (status != Il2CppStatus.Ok) return status;
                snapshot = Il2CppBridgeSnapshot.FromNative(native);
                return Il2CppStatus.Ok;
            }
            finally
            {
                lock (lifecycleGate)
                {
                    activeDiagCalls--;
                    if (disposed && activeDiagCalls == 0)
                        Monitor.PulseAll(lifecycleGate);
                }
            }
        }

        Il2CppStatus CheckTarget(IntPtr target)
        {
            var guard = CheckThread();
            return guard == Il2CppStatus.Ok && target == IntPtr.Zero ? Il2CppStatus.InvalidArgument : guard;
        }

        // Keep the public API and value checks here. The transport contract
        // generates the guarded native call and its exact managed fallback.
        public Il2CppStatus TryGetMainCamera(out IntPtr camera) =>
            CameraGetMain(out camera);

        public Il2CppStatus TryGetComponentTransform(IntPtr component, out IntPtr transform) =>
            ComponentGetTransform(component, out transform);

        public Il2CppStatus TryGetCameraTargetTexture(IntPtr camera, out IntPtr texture) =>
            CameraGetTargetTexture(camera, out texture);

        public Il2CppStatus TrySetCameraTargetTexture(IntPtr camera, IntPtr texture) =>
            CameraSetTargetTexture(camera, texture, valid: true);

        public Il2CppStatus TryGetCameraProjectionMatrix(IntPtr camera, out Il2CppMat4 matrix) =>
            CameraGetProjectionMatrix(camera, out matrix);

        public Il2CppStatus TrySetCameraProjectionMatrix(IntPtr camera, in Il2CppMat4 matrix) =>
            CameraSetProjectionMatrix(camera, in matrix, valid: IsFinite(in matrix));

        public Il2CppStatus TryResetCameraProjectionMatrix(IntPtr camera) =>
            CameraResetProjectionMatrix(camera);

        public Il2CppStatus TryGetCameraWorldToCameraMatrix(IntPtr camera, out Il2CppMat4 matrix) =>
            CameraGetWorldToCameraMatrix(camera, out matrix);

        public Il2CppStatus TrySetCameraWorldToCameraMatrix(IntPtr camera, in Il2CppMat4 matrix) =>
            CameraSetWorldToCameraMatrix(camera, in matrix, valid: IsFinite(in matrix));

        public Il2CppStatus TryResetCameraWorldToCameraMatrix(IntPtr camera) =>
            CameraResetWorldToCameraMatrix(camera);

        public Il2CppStatus TryGetCameraClipPlanes(IntPtr camera, out float nearClip, out float farClip)
        {
            farClip = 0f;
            var status = CameraGetNearClipPlane(camera, out nearClip);
            if (status != Il2CppStatus.Ok) return status;
            status = CameraGetFarClipPlane(camera, out farClip);
            if (status != Il2CppStatus.Ok) return status;
            return nearClip > 0f && farClip > nearClip && float.IsFinite(farClip)
                ? Il2CppStatus.Ok : Il2CppStatus.InvalidValue;
        }

        public Il2CppStatus TryGetCameraFieldOfView(IntPtr camera, out float fov) =>
            CameraGetFieldOfView(camera, out fov);

        public Il2CppStatus TrySetCameraFieldOfView(IntPtr camera, float fov) =>
            CameraSetFieldOfView(camera, fov, valid: fov > 0f && fov < 180f);

        public Il2CppStatus TryRenderCamera(IntPtr camera) =>
            CameraRender(camera);

        public Il2CppStatus TryGetTransformPosition(IntPtr transform, out Il2CppVec3 position) =>
            TransformGetPosition(transform, out position);

        public Il2CppStatus TrySetTransformPosition(IntPtr transform, in Il2CppVec3 position) =>
            TransformSetPosition(transform, in position, valid: IsFinite(position));

        public Il2CppStatus TryGetTransformRotation(IntPtr transform, out Il2CppQuat rotation) =>
            TransformGetRotation(transform, out rotation);

        public Il2CppStatus TrySetTransformRotation(IntPtr transform, in Il2CppQuat rotation) =>
            TransformSetRotation(transform, in rotation, valid: IsValidUnitQuat(rotation));

        public Il2CppStatus TryIsRenderTextureCreated(IntPtr renderTexture, out bool created) =>
            RenderTextureIsCreated(renderTexture, out created);

        public Il2CppStatus TryCreateRenderTexture(IntPtr renderTexture, out bool created) =>
            RenderTextureCreate(renderTexture, out created);

        public Il2CppStatus TryReleaseRenderTexture(IntPtr renderTexture) =>
            RenderTextureRelease(renderTexture);

        public Il2CppStatus TryGetNativeTexturePtr(IntPtr texture, out IntPtr nativePtr) =>
            TextureGetNativeTexturePtr(texture, out nativePtr);

        public Il2CppStatus TryGetTextureSize(IntPtr texture, out int width, out int height)
        {
            height = 0;
            var status = TextureGetWidth(texture, out width);
            return status == Il2CppStatus.Ok ? TextureGetHeight(texture, out height) : status;
        }

        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != ownerThreadId)
                throw new InvalidOperationException("Dispose must run on the Unity owner thread.");
            (transport as NativeIl2CppIcallTransport)?.CheckDisposal();
            lock (lifecycleGate)
            {
                if (disposed) return;
                disposed = true;
                while (activeDiagCalls > 0)
                    Monitor.Wait(lifecycleGate);
            }
            try { transport.Dispose(); }
            catch
            {
                // Failed native drain retains the DLL. Let the owner retry.
                disposed = false;
                throw;
            }
        }

        static bool IsFinite(Il2CppVec3 v) =>
            !(float.IsNaN(v.X) || float.IsInfinity(v.X) ||
              float.IsNaN(v.Y) || float.IsInfinity(v.Y) ||
              float.IsNaN(v.Z) || float.IsInfinity(v.Z));

        internal static unsafe bool IsFinite(in Il2CppMat4 m)
        {
            fixed (float* p = m.M)
            {
                for (int i = 0; i < 16; i++)
                {
                    if (float.IsNaN(p[i]) || float.IsInfinity(p[i])) return false;
                }
            }
            return true;
        }

        static bool IsValidUnitQuat(Il2CppQuat q)
        {
            if (float.IsNaN(q.X) || float.IsInfinity(q.X) ||
                float.IsNaN(q.Y) || float.IsInfinity(q.Y) ||
                float.IsNaN(q.Z) || float.IsInfinity(q.Z) ||
                float.IsNaN(q.W) || float.IsInfinity(q.W))
                return false;
            float normSq = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
            return Math.Abs(normSq - 1f) <= 0.002f;
        }
    }
}
