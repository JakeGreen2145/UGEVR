using System;
using System.Runtime.CompilerServices;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppAudioAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    public sealed unsafe partial class Il2CppAudioListenerClient : IDisposable
    {
        public bool OwnsNativeSession => lifetime.OwnsSession;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;

        public UgevrIl2CppAudioStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppAudioAbiMode abiOverride = UgevrIl2CppAudioAbiMode.Auto,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default,
            uint arrayDataOffset = 0u)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppAudioStatus.InvalidArgument;
            UgevrIl2CppAudioInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppAudioInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            p.ArrayDataOffset = arrayDataOffset;
            p.MarshalObject = marshalObject;
            p.MarshalUser = marshalUser;
            return InitializeRaw(ref p);
        }

        public UgevrIl2CppAudioStatus Shutdown() => lifetime.Shutdown(api);

        public UgevrIl2CppAudioStatus DiscoverActiveListener(
            out UgevrIl2CppAudioListenerInfoNative info,
            bool forceRediscover = false)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                info = default;
                info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                info.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out info);
            info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioListenerInfoNative* p = &info)
            {
                st = (UgevrIl2CppAudioStatus)api.DiscoverActiveListener(forceRediscover ? (byte)1 : (byte)0, p);
            }
            if (st != UgevrIl2CppAudioStatus.Ok)
            {
                info = default;
                info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                info.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppAudioStatus ReadListenerPose(IntPtr listenerObject, out UgevrIl2CppAudioPoseNative pose)
        {
            if (listenerObject == IntPtr.Zero)
            {
                pose = default;
                return UgevrIl2CppAudioStatus.InvalidArgument;
            }
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                pose = default;
                return call.Rejection;
            }
            Unsafe.SkipInit(out pose);
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioPoseNative* p = &pose)
            {
                st = (UgevrIl2CppAudioStatus)api.ReadListenerPose(listenerObject, p);
            }
            if (st != UgevrIl2CppAudioStatus.Ok) pose = default;
            return st;
        }

        public UgevrIl2CppAudioStatus SyncActiveListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioListenerInfoNative syncedInfo,
            bool forceRediscover = false)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                syncedInfo = default;
                syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                syncedInfo.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out syncedInfo);
            syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
            syncedInfo.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioPoseNative* pPose = &hmdWorldPose)
            fixed (UgevrIl2CppAudioListenerInfoNative* pInfo = &syncedInfo)
            {
                st = (UgevrIl2CppAudioStatus)api.SyncActiveListenerPose(pPose, forceRediscover ? (byte)1 : (byte)0, pInfo);
            }
            if (st != UgevrIl2CppAudioStatus.Ok)
            {
                syncedInfo = default;
                syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                syncedInfo.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppAudioStatus SyncActiveListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            bool forceRediscover = false)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppAudioPoseNative* pPose = &hmdWorldPose)
            {
                return (UgevrIl2CppAudioStatus)api.SyncActiveListenerPose(pPose, forceRediscover ? (byte)1 : (byte)0, null);
            }
        }

        public UgevrIl2CppAudioStatus SyncListenerPose(IntPtr listenerObject, in UgevrIl2CppAudioPoseNative hmdWorldPose)
        {
            if (listenerObject == IntPtr.Zero) return UgevrIl2CppAudioStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppAudioPoseNative* pPose = &hmdWorldPose)
            {
                return (UgevrIl2CppAudioStatus)api.SyncListenerPose(listenerObject, pPose);
            }
        }

        public UgevrIl2CppAudioStatus RestoreListener(IntPtr listenerObject)
        {
            if (listenerObject == IntPtr.Zero) return UgevrIl2CppAudioStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppAudioStatus)api.RestoreListener(listenerObject);
        }

        public UgevrIl2CppAudioStatus RestoreAllListeners(out UgevrIl2CppAudioRestoreSummaryNative summary)
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                summary = default;
                summary.StructSize = (uint)sizeof(UgevrIl2CppAudioRestoreSummaryNative);
                summary.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out summary);
            summary.StructSize = (uint)sizeof(UgevrIl2CppAudioRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            fixed (UgevrIl2CppAudioRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppAudioStatus)api.RestoreAll(p);
            }
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}
