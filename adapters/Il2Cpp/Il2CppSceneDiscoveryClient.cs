using System;
using System.Runtime.CompilerServices;
using System.Text;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppSceneAbiMode : uint
    {
        Unknown = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    public unsafe partial struct UgevrIl2CppSceneEntryNative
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

    public unsafe partial struct UgevrIl2CppSceneSnapshotNative
    {
        public string ReadActiveSceneName()
        {
            fixed (byte* p = ActiveSceneName)
            {
                int len = 0;
                while (len < 64 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }

        public string ReadActiveScenePath()
        {
            fixed (byte* p = ActiveScenePath)
            {
                int len = 0;
                while (len < 128 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }

        public UgevrIl2CppSceneEntryNative GetSceneEntry(int index)
        {
            if (index < 0 || index >= MaxEnumeratedScenes)
                throw new ArgumentOutOfRangeException(nameof(index));
            fixed (byte* p = ScenesRaw)
            {
                return ((UgevrIl2CppSceneEntryNative*)p)[index];
            }
        }
    }

    public sealed unsafe partial class Il2CppSceneDiscoveryClient : IDisposable
    {
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;

        public UgevrIl2CppSceneStatus Initialize(IntPtr gameAssemblyModule)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppSceneStatus.InvalidArgument;
            UgevrIl2CppSceneInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppSceneInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            return InitializeRaw(ref p);
        }

        public UgevrIl2CppSceneStatus PollScene(out UgevrIl2CppSceneSnapshotNative snapshot)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppSceneSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            // Skip redundant 2,664-byte managed zero-fill: UgevrIl2CppScene_PollScene writes
            // the full struct via memcpy on steady-state or zeroes it via ClearOutputKeepingHeader on error.
            Unsafe.SkipInit(out snapshot);
            snapshot.StructSize = (uint)sizeof(UgevrIl2CppSceneSnapshotNative);
            snapshot.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppSceneStatus st;
            fixed (UgevrIl2CppSceneSnapshotNative* p = &snapshot)
            {
                st = (UgevrIl2CppSceneStatus)api.PollScene(p);
            }
            if (st != UgevrIl2CppSceneStatus.Ok)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppSceneSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppSceneStatus Shutdown() => lifetime.Shutdown(api);

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}
