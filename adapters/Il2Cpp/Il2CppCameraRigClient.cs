using System;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppRigAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    public unsafe partial struct UgevrIl2CppRigPoseNative
    {
        public UgevrIl2CppRigPoseNative(
            float posX, float posY, float posZ,
            float rotX, float rotY, float rotZ, float rotW)
        {
            PosX = posX;
            PosY = posY;
            PosZ = posZ;
            RotX = rotX;
            RotY = rotY;
            RotZ = rotZ;
            RotW = rotW;
        }
    }

    public sealed unsafe partial class Il2CppCameraRigClient : IDisposable
    {
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;

        public UgevrIl2CppRigStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppRigAbiMode abiOverride = UgevrIl2CppRigAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            UgevrIl2CppRigInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppRigInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            return InitializeRaw(ref p);
        }

        public UgevrIl2CppRigStatus Shutdown() => lifetime.Shutdown(api);

        public UgevrIl2CppRigStatus ReadWorldPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)api.ReadWorldPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus ReadLocalPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)api.ReadLocalPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus WriteWorldPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)api.WriteWorldPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus WriteLocalPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)api.WriteLocalPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus RestoreMount(IntPtr transformObject)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppRigStatus)api.RestoreMount(transformObject);
        }

        public UgevrIl2CppRigStatus RestoreAll(out UgevrIl2CppRigRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppRigRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppRigStatus)api.RestoreAll(p);
            }
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}
