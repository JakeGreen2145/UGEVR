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

    public enum Il2CppSymbolId : uint
    {
        ApplicationGetUnityVersion = 0,
        ComponentGetTransform,
        ComponentGetGameObject,
        BehaviourGetEnabled,
        BehaviourSetEnabled,
        BehaviourGetIsActiveAndEnabled,
        CameraGetMain,
        CameraGetTargetTexture,
        CameraSetTargetTexture,
        CameraGetProjectionMatrix,
        CameraSetProjectionMatrix,
        CameraResetProjectionMatrix,
        CameraGetWorldToCameraMatrix,
        CameraSetWorldToCameraMatrix,
        CameraResetWorldToCameraMatrix,
        CameraGetCullingMatrix,
        CameraSetCullingMatrix,
        CameraResetCullingMatrix,
        CameraGetRect,
        CameraSetRect,
        CameraGetFieldOfView,
        CameraSetFieldOfView,
        CameraGetNearClipPlane,
        CameraGetFarClipPlane,
        CameraGetCullingMask,
        CameraSetCullingMask,
        CameraRender,
        TransformGetPosition,
        TransformSetPosition,
        TransformGetRotation,
        TransformSetRotation,
        TransformGetLocalPosition,
        TransformSetLocalPosition,
        TransformGetLocalRotation,
        TransformSetLocalRotation,
        RenderTextureCreate,
        RenderTextureRelease,
        RenderTextureIsCreated,
        TextureGetNativeTexturePtr,
        TextureGetWidth,
        TextureGetHeight,
        Count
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

    public sealed class Il2CppManagedFallbacks
    {
        public Func<IntPtr> CameraGetMain { get; set; }
        public Func<IntPtr, IntPtr> ComponentGetTransform { get; set; }
        public Func<IntPtr, IntPtr> CameraGetTargetTexture { get; set; }
        public Action<IntPtr, IntPtr> CameraSetTargetTexture { get; set; }
        public Func<IntPtr, Il2CppMat4> CameraGetProjectionMatrix { get; set; }
        public Action<IntPtr, Il2CppMat4> CameraSetProjectionMatrix { get; set; }
        public Action<IntPtr> CameraResetProjectionMatrix { get; set; }
        public Func<IntPtr, Il2CppMat4> CameraGetWorldToCameraMatrix { get; set; }
        public Action<IntPtr, Il2CppMat4> CameraSetWorldToCameraMatrix { get; set; }
        public Action<IntPtr> CameraResetWorldToCameraMatrix { get; set; }
        public Func<IntPtr, float> CameraGetFieldOfView { get; set; }
        public Action<IntPtr, float> CameraSetFieldOfView { get; set; }
        public Func<IntPtr, float> CameraGetNearClipPlane { get; set; }
        public Func<IntPtr, float> CameraGetFarClipPlane { get; set; }
        public Action<IntPtr> CameraRender { get; set; }
        public Func<IntPtr, Il2CppVec3> TransformGetPosition { get; set; }
        public Action<IntPtr, Il2CppVec3> TransformSetPosition { get; set; }
        public Func<IntPtr, Il2CppQuat> TransformGetRotation { get; set; }
        public Action<IntPtr, Il2CppQuat> TransformSetRotation { get; set; }
        public Func<IntPtr, bool> RenderTextureCreate { get; set; }
        public Action<IntPtr> RenderTextureRelease { get; set; }
        public Func<IntPtr, bool> RenderTextureIsCreated { get; set; }
        public Func<IntPtr, IntPtr> TextureGetNativeTexturePtr { get; set; }
        public Func<IntPtr, int> TextureGetWidth { get; set; }
        public Func<IntPtr, int> TextureGetHeight { get; set; }
    }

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

    public sealed class NativeIl2CppIcallTransport : IIl2CppIcallTransport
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
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus OutPtrFn(out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutPtrFn(IntPtr obj, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjSetPtrFn(IntPtr obj, IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjVoidFn(IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutMat4Fn(IntPtr obj, out Il2CppMat4 result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjInMat4Fn(IntPtr obj, in Il2CppMat4 value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutFloatFn(IntPtr obj, out float result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjSetFloatFn(IntPtr obj, float value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutVec3Fn(IntPtr obj, out Il2CppVec3 result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjInVec3Fn(IntPtr obj, in Il2CppVec3 value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutQuatFn(IntPtr obj, out Il2CppQuat result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjInQuatFn(IntPtr obj, in Il2CppQuat value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutByteFn(IntPtr obj, out byte result);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate Il2CppStatus ObjOutIntFn(IntPtr obj, out int result);

        const int DisposingBit = unchecked((int)0x80000000);
        const int ActiveCountMask = 0x7FFFFFFF;
        static readonly uint DiagnosticsNativeSize = (uint)Marshal.SizeOf<Il2CppBridgeDiagnosticsNative>();

        readonly object lifecycleGate = new object();
        IntPtr library;
        // Bit 31: disposing or unloaded. Bits 0..30: active native call count.
        int callState;
        readonly BindModuleFn bindModule;
        readonly DrainFn drain;
        readonly ReadDiagFn readDiag;
        readonly ObjOutPtrFn componentGetTransform;
        readonly OutPtrFn cameraGetMain;
        readonly ObjOutPtrFn cameraGetTargetTexture;
        readonly ObjSetPtrFn cameraSetTargetTexture;
        readonly ObjOutMat4Fn cameraGetProjectionMatrix;
        readonly ObjInMat4Fn cameraSetProjectionMatrix;
        readonly ObjVoidFn cameraResetProjectionMatrix;
        readonly ObjOutMat4Fn cameraGetWorldToCameraMatrix;
        readonly ObjInMat4Fn cameraSetWorldToCameraMatrix;
        readonly ObjVoidFn cameraResetWorldToCameraMatrix;
        readonly ObjOutFloatFn cameraGetFov;
        readonly ObjSetFloatFn cameraSetFov;
        readonly ObjOutFloatFn cameraGetNear;
        readonly ObjOutFloatFn cameraGetFar;
        readonly ObjVoidFn cameraRender;
        readonly ObjOutVec3Fn transformGetPosition;
        readonly ObjInVec3Fn transformSetPosition;
        readonly ObjOutQuatFn transformGetRotation;
        readonly ObjInQuatFn transformSetRotation;
        readonly ObjOutByteFn rtCreate;
        readonly ObjVoidFn rtRelease;
        readonly ObjOutByteFn rtIsCreated;
        readonly ObjOutPtrFn texGetNativePtr;
        readonly ObjOutIntFn texGetWidth;
        readonly ObjOutIntFn texGetHeight;

        public NativeIl2CppIcallTransport(string bridgeDllPath)
        {
            if (string.IsNullOrEmpty(bridgeDllPath))
                throw new ArgumentException("Bridge DLL path is required.", nameof(bridgeDllPath));
            library = NativeLibrary.Load(bridgeDllPath);
            try
            {
                bindModule = Load<BindModuleFn>("UgevrIl2CppBindModule");
                drain = Load<DrainFn>("UgevrIl2CppDrain");
                readDiag = Load<ReadDiagFn>("UgevrIl2CppReadDiagnostics");
                componentGetTransform = Load<ObjOutPtrFn>("UgevrIl2CppComponentGetTransform");
                cameraGetMain = Load<OutPtrFn>("UgevrIl2CppCameraGetMain");
                cameraGetTargetTexture = Load<ObjOutPtrFn>("UgevrIl2CppCameraGetTargetTexture");
                cameraSetTargetTexture = Load<ObjSetPtrFn>("UgevrIl2CppCameraSetTargetTexture");
                cameraGetProjectionMatrix = Load<ObjOutMat4Fn>("UgevrIl2CppCameraGetProjectionMatrix");
                cameraSetProjectionMatrix = Load<ObjInMat4Fn>("UgevrIl2CppCameraSetProjectionMatrix");
                cameraResetProjectionMatrix = Load<ObjVoidFn>("UgevrIl2CppCameraResetProjectionMatrix");
                cameraGetWorldToCameraMatrix = Load<ObjOutMat4Fn>("UgevrIl2CppCameraGetWorldToCameraMatrix");
                cameraSetWorldToCameraMatrix = Load<ObjInMat4Fn>("UgevrIl2CppCameraSetWorldToCameraMatrix");
                cameraResetWorldToCameraMatrix = Load<ObjVoidFn>("UgevrIl2CppCameraResetWorldToCameraMatrix");
                cameraGetFov = Load<ObjOutFloatFn>("UgevrIl2CppCameraGetFieldOfView");
                cameraSetFov = Load<ObjSetFloatFn>("UgevrIl2CppCameraSetFieldOfView");
                cameraGetNear = Load<ObjOutFloatFn>("UgevrIl2CppCameraGetNearClipPlane");
                cameraGetFar = Load<ObjOutFloatFn>("UgevrIl2CppCameraGetFarClipPlane");
                cameraRender = Load<ObjVoidFn>("UgevrIl2CppCameraRender");
                transformGetPosition = Load<ObjOutVec3Fn>("UgevrIl2CppTransformGetPosition");
                transformSetPosition = Load<ObjInVec3Fn>("UgevrIl2CppTransformSetPosition");
                transformGetRotation = Load<ObjOutQuatFn>("UgevrIl2CppTransformGetRotation");
                transformSetRotation = Load<ObjInQuatFn>("UgevrIl2CppTransformSetRotation");
                rtCreate = Load<ObjOutByteFn>("UgevrIl2CppRenderTextureCreate");
                rtRelease = Load<ObjVoidFn>("UgevrIl2CppRenderTextureRelease");
                rtIsCreated = Load<ObjOutByteFn>("UgevrIl2CppRenderTextureIsCreated");
                texGetNativePtr = Load<ObjOutPtrFn>("UgevrIl2CppTextureGetNativeTexturePtr");
                texGetWidth = Load<ObjOutIntFn>("UgevrIl2CppTextureGetWidth");
                texGetHeight = Load<ObjOutIntFn>("UgevrIl2CppTextureGetHeight");
            }
            catch
            {
                NativeLibrary.Free(library);
                library = IntPtr.Zero;
                throw;
            }
        }

        T Load<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

        bool TryEnterNativeCall()
        {
            int state = Volatile.Read(ref callState);
            while (true)
            {
                if ((state & DisposingBit) != 0)
                    return false;
                int next = state + 1;
                if ((next & DisposingBit) != 0)
                    return false;
                int prev = Interlocked.CompareExchange(ref callState, next, state);
                if (prev == state)
                    return true;
                state = prev;
            }
        }

        void ExitNativeCall()
        {
            int remaining = Interlocked.Decrement(ref callState);
            if (remaining == DisposingBit)
            {
                lock (lifecycleGate)
                {
                    Monitor.PulseAll(lifecycleGate);
                }
            }
        }

        public Il2CppStatus BindModule(IntPtr gameAssemblyModule, string unityVersionOverride)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try
            {
                return bindModule(gameAssemblyModule, unityVersionOverride, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                ExitNativeCall();
            }
        }

        public Il2CppStatus Drain()
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Ok;
            try
            {
                return drain();
            }
            finally
            {
                ExitNativeCall();
            }
        }

        public Il2CppStatus ReadDiagnostics(out Il2CppBridgeDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try
            {
                return readDiag(out diagnostics, DiagnosticsNativeSize);
            }
            finally
            {
                ExitNativeCall();
            }
        }

        public Il2CppStatus ComponentGetTransform(IntPtr component, out IntPtr transform)
        {
            transform = IntPtr.Zero;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return componentGetTransform(component, out transform); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetMain(out IntPtr camera)
        {
            camera = IntPtr.Zero;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetMain(out camera); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetTargetTexture(IntPtr camera, out IntPtr texture)
        {
            texture = IntPtr.Zero;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetTargetTexture(camera, out texture); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraSetTargetTexture(IntPtr camera, IntPtr texture)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraSetTargetTexture(camera, texture); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetProjectionMatrix(IntPtr camera, out Il2CppMat4 matrix)
        {
            matrix = default;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetProjectionMatrix(camera, out matrix); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraSetProjectionMatrix(IntPtr camera, in Il2CppMat4 matrix)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraSetProjectionMatrix(camera, in matrix); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraResetProjectionMatrix(IntPtr camera)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraResetProjectionMatrix(camera); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetWorldToCameraMatrix(IntPtr camera, out Il2CppMat4 matrix)
        {
            matrix = default;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetWorldToCameraMatrix(camera, out matrix); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraSetWorldToCameraMatrix(IntPtr camera, in Il2CppMat4 matrix)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraSetWorldToCameraMatrix(camera, in matrix); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraResetWorldToCameraMatrix(IntPtr camera)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraResetWorldToCameraMatrix(camera); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetFieldOfView(IntPtr camera, out float fov)
        {
            fov = 0f;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetFov(camera, out fov); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraSetFieldOfView(IntPtr camera, float fov)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraSetFov(camera, fov); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetNearClipPlane(IntPtr camera, out float nearClip)
        {
            nearClip = 0f;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetNear(camera, out nearClip); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraGetFarClipPlane(IntPtr camera, out float farClip)
        {
            farClip = 0f;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraGetFar(camera, out farClip); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus CameraRender(IntPtr camera)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return cameraRender(camera); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus TransformGetPosition(IntPtr transform, out Il2CppVec3 position)
        {
            position = default;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return transformGetPosition(transform, out position); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus TransformSetPosition(IntPtr transform, in Il2CppVec3 position)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return transformSetPosition(transform, in position); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus TransformGetRotation(IntPtr transform, out Il2CppQuat rotation)
        {
            rotation = default;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return transformGetRotation(transform, out rotation); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus TransformSetRotation(IntPtr transform, in Il2CppQuat rotation)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return transformSetRotation(transform, in rotation); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus RenderTextureCreate(IntPtr renderTexture, out bool created)
        {
            created = false;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try
            {
                var status = rtCreate(renderTexture, out byte raw);
                created = raw != 0;
                return status;
            }
            finally
            {
                ExitNativeCall();
            }
        }

        public Il2CppStatus RenderTextureRelease(IntPtr renderTexture)
        {
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return rtRelease(renderTexture); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus RenderTextureIsCreated(IntPtr renderTexture, out bool created)
        {
            created = false;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try
            {
                var status = rtIsCreated(renderTexture, out byte raw);
                created = raw != 0;
                return status;
            }
            finally
            {
                ExitNativeCall();
            }
        }

        public Il2CppStatus TextureGetNativeTexturePtr(IntPtr texture, out IntPtr nativePtr)
        {
            nativePtr = IntPtr.Zero;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return texGetNativePtr(texture, out nativePtr); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus TextureGetWidth(IntPtr texture, out int width)
        {
            width = 0;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return texGetWidth(texture, out width); }
            finally { ExitNativeCall(); }
        }

        public Il2CppStatus TextureGetHeight(IntPtr texture, out int height)
        {
            height = 0;
            if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
            try { return texGetHeight(texture, out height); }
            finally { ExitNativeCall(); }
        }

        public void Dispose()
        {
            IntPtr handleToFree;
            lock (lifecycleGate)
            {
                if (library == IntPtr.Zero) return;
                int prev = Interlocked.Or(ref callState, DisposingBit);
                if ((prev & DisposingBit) != 0) return;

                while ((Volatile.Read(ref callState) & ActiveCountMask) != 0)
                    Monitor.Wait(lifecycleGate);

                var status = drain();
                if (status == Il2CppStatus.Busy || status == Il2CppStatus.WrongThread)
                {
                    Interlocked.And(ref callState, ~DisposingBit);
                    Monitor.PulseAll(lifecycleGate);
                    throw new InvalidOperationException("Cannot unload native bridge while active or off the owner thread: " + status);
                }

                handleToFree = library;
                library = IntPtr.Zero;
            }
            if (!Environment.HasShutdownStarted)
            {
                NativeLibrary.Free(handleToFree);
            }
        }
    }

    public sealed class Il2CppIcallClient : IDisposable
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

        public Il2CppStatus TryGetMainCamera(out IntPtr camera)
        {
            camera = IntPtr.Zero;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            var status = transport.CameraGetMain(out camera);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetMain != null)
            {
                camera = fallbacks.CameraGetMain();
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetComponentTransform(IntPtr component, out IntPtr transform)
        {
            transform = IntPtr.Zero;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (component == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.ComponentGetTransform(component, out transform);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.ComponentGetTransform != null)
            {
                transform = fallbacks.ComponentGetTransform(component);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetCameraTargetTexture(IntPtr camera, out IntPtr texture)
        {
            texture = IntPtr.Zero;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraGetTargetTexture(camera, out texture);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetTargetTexture != null)
            {
                texture = fallbacks.CameraGetTargetTexture(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TrySetCameraTargetTexture(IntPtr camera, IntPtr texture)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraSetTargetTexture(camera, texture);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraSetTargetTexture != null)
            {
                fallbacks.CameraSetTargetTexture(camera, texture);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetCameraProjectionMatrix(IntPtr camera, out Il2CppMat4 matrix)
        {
            matrix = default;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraGetProjectionMatrix(camera, out matrix);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetProjectionMatrix != null)
            {
                matrix = fallbacks.CameraGetProjectionMatrix(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TrySetCameraProjectionMatrix(IntPtr camera, in Il2CppMat4 matrix)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            if (!IsFinite(matrix)) return Il2CppStatus.InvalidValue;
            var status = transport.CameraSetProjectionMatrix(camera, in matrix);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraSetProjectionMatrix != null)
            {
                fallbacks.CameraSetProjectionMatrix(camera, matrix);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryResetCameraProjectionMatrix(IntPtr camera)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraResetProjectionMatrix(camera);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraResetProjectionMatrix != null)
            {
                fallbacks.CameraResetProjectionMatrix(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetCameraWorldToCameraMatrix(IntPtr camera, out Il2CppMat4 matrix)
        {
            matrix = default;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraGetWorldToCameraMatrix(camera, out matrix);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetWorldToCameraMatrix != null)
            {
                matrix = fallbacks.CameraGetWorldToCameraMatrix(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TrySetCameraWorldToCameraMatrix(IntPtr camera, in Il2CppMat4 matrix)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            if (!IsFinite(matrix)) return Il2CppStatus.InvalidValue;
            var status = transport.CameraSetWorldToCameraMatrix(camera, in matrix);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraSetWorldToCameraMatrix != null)
            {
                fallbacks.CameraSetWorldToCameraMatrix(camera, matrix);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryResetCameraWorldToCameraMatrix(IntPtr camera)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraResetWorldToCameraMatrix(camera);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraResetWorldToCameraMatrix != null)
            {
                fallbacks.CameraResetWorldToCameraMatrix(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetCameraClipPlanes(IntPtr camera, out float nearClip, out float farClip)
        {
            nearClip = 0f;
            farClip = 0f;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;

            var nearStatus = transport.CameraGetNearClipPlane(camera, out nearClip);
            if (nearStatus == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetNearClipPlane != null)
            {
                nearClip = fallbacks.CameraGetNearClipPlane(camera);
                nearStatus = Il2CppStatus.Ok;
            }
            if (nearStatus != Il2CppStatus.Ok) return nearStatus;

            var farStatus = transport.CameraGetFarClipPlane(camera, out farClip);
            if (farStatus == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetFarClipPlane != null)
            {
                farClip = fallbacks.CameraGetFarClipPlane(camera);
                farStatus = Il2CppStatus.Ok;
            }
            if (farStatus != Il2CppStatus.Ok) return farStatus;

            if (float.IsNaN(nearClip) || float.IsInfinity(nearClip) ||
                float.IsNaN(farClip) || float.IsInfinity(farClip) ||
                nearClip <= 0f || farClip <= nearClip)
            {
                return Il2CppStatus.InvalidValue;
            }
            return Il2CppStatus.Ok;
        }

        public Il2CppStatus TryGetCameraFieldOfView(IntPtr camera, out float fov)
        {
            fov = 0f;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraGetFieldOfView(camera, out fov);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraGetFieldOfView != null)
            {
                fov = fallbacks.CameraGetFieldOfView(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TrySetCameraFieldOfView(IntPtr camera, float fov)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            if (float.IsNaN(fov) || float.IsInfinity(fov) || fov <= 0f || fov >= 180f)
                return Il2CppStatus.InvalidValue;
            var status = transport.CameraSetFieldOfView(camera, fov);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraSetFieldOfView != null)
            {
                fallbacks.CameraSetFieldOfView(camera, fov);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryRenderCamera(IntPtr camera)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (camera == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.CameraRender(camera);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.CameraRender != null)
            {
                fallbacks.CameraRender(camera);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetTransformPosition(IntPtr transform, out Il2CppVec3 position)
        {
            position = default;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (transform == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.TransformGetPosition(transform, out position);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.TransformGetPosition != null)
            {
                position = fallbacks.TransformGetPosition(transform);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TrySetTransformPosition(IntPtr transform, in Il2CppVec3 position)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (transform == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            if (!IsFinite(position)) return Il2CppStatus.InvalidValue;
            var status = transport.TransformSetPosition(transform, in position);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.TransformSetPosition != null)
            {
                fallbacks.TransformSetPosition(transform, position);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetTransformRotation(IntPtr transform, out Il2CppQuat rotation)
        {
            rotation = default;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (transform == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.TransformGetRotation(transform, out rotation);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.TransformGetRotation != null)
            {
                rotation = fallbacks.TransformGetRotation(transform);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TrySetTransformRotation(IntPtr transform, in Il2CppQuat rotation)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (transform == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            if (!IsValidUnitQuat(rotation)) return Il2CppStatus.InvalidValue;
            var status = transport.TransformSetRotation(transform, in rotation);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.TransformSetRotation != null)
            {
                fallbacks.TransformSetRotation(transform, rotation);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryIsRenderTextureCreated(IntPtr renderTexture, out bool created)
        {
            created = false;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (renderTexture == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.RenderTextureIsCreated(renderTexture, out created);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.RenderTextureIsCreated != null)
            {
                created = fallbacks.RenderTextureIsCreated(renderTexture);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryCreateRenderTexture(IntPtr renderTexture, out bool created)
        {
            created = false;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (renderTexture == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.RenderTextureCreate(renderTexture, out created);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.RenderTextureCreate != null)
            {
                created = fallbacks.RenderTextureCreate(renderTexture);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryReleaseRenderTexture(IntPtr renderTexture)
        {
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (renderTexture == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.RenderTextureRelease(renderTexture);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.RenderTextureRelease != null)
            {
                fallbacks.RenderTextureRelease(renderTexture);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetNativeTexturePtr(IntPtr texture, out IntPtr nativePtr)
        {
            nativePtr = IntPtr.Zero;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (texture == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var status = transport.TextureGetNativeTexturePtr(texture, out nativePtr);
            if (status == Il2CppStatus.SymbolUnavailable && fallbacks?.TextureGetNativeTexturePtr != null)
            {
                nativePtr = fallbacks.TextureGetNativeTexturePtr(texture);
                return Il2CppStatus.Ok;
            }
            return status;
        }

        public Il2CppStatus TryGetTextureSize(IntPtr texture, out int width, out int height)
        {
            width = 0;
            height = 0;
            var guard = CheckThread();
            if (guard != Il2CppStatus.Ok) return guard;
            if (texture == IntPtr.Zero) return Il2CppStatus.InvalidArgument;
            var wStatus = transport.TextureGetWidth(texture, out width);
            if (wStatus == Il2CppStatus.SymbolUnavailable && fallbacks?.TextureGetWidth != null)
            {
                width = fallbacks.TextureGetWidth(texture);
                wStatus = Il2CppStatus.Ok;
            }
            if (wStatus != Il2CppStatus.Ok) return wStatus;

            var hStatus = transport.TextureGetHeight(texture, out height);
            if (hStatus == Il2CppStatus.SymbolUnavailable && fallbacks?.TextureGetHeight != null)
            {
                height = fallbacks.TextureGetHeight(texture);
                hStatus = Il2CppStatus.Ok;
            }
            return hStatus;
        }

        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != ownerThreadId)
                throw new InvalidOperationException("Dispose must run on the Unity owner thread.");
            lock (lifecycleGate)
            {
                if (disposed) return;
                disposed = true;
                while (activeDiagCalls > 0)
                    Monitor.Wait(lifecycleGate);
            }
            transport.Dispose();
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
