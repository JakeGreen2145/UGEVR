using System;
using System.Runtime.CompilerServices;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppDepthAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    [Flags]
    public enum UgevrIl2CppDepthModeFlags : uint
    {
        None = 0u,
        Depth = 1u << 0,
        DepthNormals = 1u << 1,
        MotionVectors = 1u << 2
    }

    public sealed unsafe partial class Il2CppDepthTextureClient : IDisposable
    {
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;

        public UgevrIl2CppDepthStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppDepthAbiMode abiOverride = UgevrIl2CppDepthAbiMode.Auto,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            UgevrIl2CppDepthInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppDepthInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            p.MarshalObject = marshalObject;
            p.MarshalUser = marshalUser;
            return InitializeRaw(ref p);
        }

        public UgevrIl2CppDepthStatus Shutdown() => lifetime.Shutdown(api);

        public UgevrIl2CppDepthStatus ReadDepthTextureMode(IntPtr cameraObject, out uint modeFlags)
        {
            if (cameraObject == IntPtr.Zero)
            {
                modeFlags = 0u;
                return UgevrIl2CppDepthStatus.InvalidArgument;
            }
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                modeFlags = 0u;
                return call.Rejection;
            }
            modeFlags = 0u;
            UgevrIl2CppDepthStatus st;
            fixed (uint* p = &modeFlags)
            {
                st = (UgevrIl2CppDepthStatus)api.ReadDepthTextureMode(cameraObject, p);
            }
            if (st != UgevrIl2CppDepthStatus.Ok) modeFlags = 0u;
            return st;
        }

        public UgevrIl2CppDepthStatus ConfigureDepthTextureMode(
            IntPtr cameraObject,
            UgevrIl2CppDepthModeFlags modeFlags,
            bool replaceExisting = false)
        {
            if (cameraObject == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppDepthStatus)api.ConfigureDepthTextureMode(
                cameraObject,
                (uint)modeFlags,
                replaceExisting ? (byte)1 : (byte)0);
        }

        public UgevrIl2CppDepthStatus RestoreCamera(IntPtr cameraObject)
        {
            if (cameraObject == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppDepthStatus)api.RestoreCamera(cameraObject);
        }

        public UgevrIl2CppDepthStatus RestoreAllCameras(out UgevrIl2CppDepthRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppDepthRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppDepthRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppDepthStatus)api.RestoreAll(p);
            }
        }

        public UgevrIl2CppDepthStatus QueryGlobalTextures(out UgevrIl2CppDepthGlobalSnapshotNative snapshot)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out snapshot);
            snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
            snapshot.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppDepthStatus st;
            fixed (UgevrIl2CppDepthGlobalSnapshotNative* p = &snapshot)
            {
                st = (UgevrIl2CppDepthStatus)api.QueryGlobalTextures(p);
            }
            if (st != UgevrIl2CppDepthStatus.Ok)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}
