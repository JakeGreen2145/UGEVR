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

    // Zero-allocation managed P/Invoke client for UgevrIl2CppAudioListener.dll.
    // Binds all 10 UgevrIl2CppAudio_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with lock-free call admission, strict ABI-version & struct-size checks,
    // Unsafe.SkipInit on admitted struct-out hot paths, retryable quiescing Shutdown(), and
    // deferred Dispose() custody that keeps ReadListenerPose, RestoreListener, RestoreAllListeners,
    // Shutdown, and ReadDiagnostics callable on the same client until cleanup succeeds cleanly.
    public sealed unsafe class Il2CppAudioListenerClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppAudioStatus> lifetime;

        readonly Il2CppAudioListenerApi api;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion => ExpectedAbiVersion;
        public bool OwnsNativeSession => lifetime.OwnsSession;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppAudioListenerClient(string dllPath)
        {
            if (sizeof(UgevrIl2CppAudioInitParamsNative) != 40 ||
                sizeof(UgevrIl2CppAudioPoseNative) != 28 ||
                sizeof(UgevrIl2CppAudioListenerInfoNative) != 72 ||
                sizeof(UgevrIl2CppAudioRestoreSummaryNative) != 24 ||
                sizeof(UgevrIl2CppAudioDiagnosticsNative) != 96)
            {
                throw new InvalidOperationException("Native audio listener struct layout mismatch.");
            }

            lifetime = NativeClientLifetime<UgevrIl2CppAudioStatus>.Load(
                dllPath, Il2CppModules.AudioListenerDllFileName, ExpectedAbiVersion,
                static handle => new Il2CppAudioListenerApi(handle), out api,
                UgevrIl2CppAudioStatus.NotInitialized, UgevrIl2CppAudioStatus.ShuttingDown, UgevrIl2CppAudioStatus.Busy);
        }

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

        public UgevrIl2CppAudioStatus InitializeRaw(ref UgevrIl2CppAudioInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppAudioInitParamsNative* p = &rawParams)
            {
                var status = (UgevrIl2CppAudioStatus)api.Initialize(p);
                if (status == UgevrIl2CppAudioStatus.Ok) lifetime.SetOwnership(true);
                return status;
            }
        }

        public UgevrIl2CppAudioStatus Shutdown() =>
            lifetime.Shutdown(api, static (UgevrIl2CppAudioDiagnosticsNative diag) =>
                diag.Initialized == 0 && diag.TrackedListenerCount == 0, requireOwner: true);

        public UgevrIl2CppAudioStatus ReadDiagnostics(out UgevrIl2CppAudioDiagnosticsNative diagnostics) =>
            lifetime.ReadDiagnostics(api, out diagnostics, OnDiagnosticsAdmittedForTest);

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
            if (!OwnsNativeSession)
            {
                info = default;
                info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                info.AbiVersion = ExpectedAbiVersion;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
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
            if (!OwnsNativeSession)
            {
                pose = default;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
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
            if (!OwnsNativeSession)
            {
                syncedInfo = default;
                syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                syncedInfo.AbiVersion = ExpectedAbiVersion;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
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
            if (!OwnsNativeSession) return UgevrIl2CppAudioStatus.NotInitialized;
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
            if (!OwnsNativeSession) return UgevrIl2CppAudioStatus.NotInitialized;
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
            if (!OwnsNativeSession) return UgevrIl2CppAudioStatus.NotInitialized;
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
            if (!OwnsNativeSession)
            {
                summary = default;
                summary.StructSize = (uint)sizeof(UgevrIl2CppAudioRestoreSummaryNative);
                summary.AbiVersion = ExpectedAbiVersion;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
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
