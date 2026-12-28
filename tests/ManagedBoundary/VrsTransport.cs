using System;
using Ugevr;

// By default uploads complete immediately. Fence tests opt into deferred
// completion and COM ownership tests supply device lifetime callbacks.
internal sealed class VrsTransport : ID3D12FoveatedVrsAbiTransport, ID3D12VrsSceneTransport
{
    readonly Func<IntPtr, int> addRef, release;
    readonly Func<bool> isDestroyed;
    IntPtr heldDevice;
    public bool ThrowMissingDll, ThrowMissingDiagnosticsExport, FailNextInitialize;
    public uint ReportedAbiVersion = D3D12FoveatedVrsBridge.AbiVersion;
    public int ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
    public int VersionCalls, InitCalls, PrepareCalls, BindCalls, NotifyCalls;
    public int DiscardCalls, InvalidateCalls, ShutdownCalls, DiagCalls;
    public uint ActivePreset, LastPreparedPreset;
    public bool Active;
    public ulong UploadFence, InFlight;
    public Action OnShutdownHook;
    public int HookStatus, HookCalls, QueuedEyes;

    public int EnableSceneHook(ref D3D12VrsUnityBinding binding, out IntPtr callback)
    {
        ++HookCalls;
        callback = HookStatus == 0 ? new IntPtr(1) : IntPtr.Zero;
        return HookStatus;
    }

    public IntPtr QueueSceneEye(ref D3D12VrsSceneEye eye)
    {
        return new IntPtr(++QueuedEyes * 4);
    }

    public VrsTransport(Func<IntPtr, int> addRef = null, Func<IntPtr, int> release = null, Func<bool> isDestroyed = null)
    {
        this.addRef = addRef;
        this.release = release;
        this.isDestroyed = isDestroyed;
    }

    void RequireLibrary()
    {
        if (ThrowMissingDll) throw new DllNotFoundException("missing");
    }

    public uint GetAbiVersion()
    {
        VersionCalls++;
        RequireLibrary();
        return ReportedAbiVersion;
    }

    public int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config)
    {
        InitCalls++;
        RequireLibrary();
        if (config.StructSize != 40u) return D3D12FoveatedVrsBridge.StatusStructSizeMismatch;
        if (config.AbiVersion != D3D12FoveatedVrsBridge.AbiVersion) return D3D12FoveatedVrsBridge.StatusUnsupportedVersion;
        if (InFlight != 0) return D3D12FoveatedVrsBridge.StatusInFlightWork;
        if (isDestroyed?.Invoke() == true) throw new InvalidOperationException("Dangling ID3D12Device");
        if (FailNextInitialize)
        {
            FailNextInitialize = false;
            return D3D12FoveatedVrsBridge.StatusFailed;
        }
        addRef?.Invoke(d3d12Device);
        heldDevice = d3d12Device;
        ActivePreset = config.Preset;
        Active = ActivePreset != 0u;
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
    {
        PrepareCalls++;
        RequireLibrary();
        if (input.StructSize != 64u) return D3D12FoveatedVrsBridge.StatusStructSizeMismatch;
        if (input.AbiVersion != D3D12FoveatedVrsBridge.AbiVersion) return D3D12FoveatedVrsBridge.StatusUnsupportedVersion;
        if (!Active || isDestroyed?.Invoke() == true) return D3D12FoveatedVrsBridge.StatusNotActive;
        LastPreparedPreset = ActivePreset;
        if (UploadFence != 0) InFlight = 1UL;
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
    {
        if (!Active || isDestroyed?.Invoke() == true) return D3D12FoveatedVrsBridge.StatusNotActive;
        BindCalls++;
        RequireLibrary();
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
    {
        NotifyCalls++;
        RequireLibrary();
        if (UploadFence != 0 && completedFenceValue >= UploadFence) InFlight = 0UL;
        remainingInFlight = InFlight;
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int DiscardPendingEyeUpload(uint eyeIndex)
    {
        DiscardCalls++;
        RequireLibrary();
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int InvalidateEye(uint eyeIndex)
    {
        if (!Active) return D3D12FoveatedVrsBridge.StatusNotActive;
        InvalidateCalls++;
        RequireLibrary();
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int Shutdown(ulong completedFenceValue)
    {
        ShutdownCalls++;
        if (OnShutdownHook != null) OnShutdownHook();
        RequireLibrary();
        if (ShutdownReturnStatus != D3D12FoveatedVrsBridge.StatusOk) return ShutdownReturnStatus;
        if (InFlight != 0 && (UploadFence == 0 || completedFenceValue < UploadFence))
            return D3D12FoveatedVrsBridge.StatusInFlightWork;
        InFlight = 0UL;
        Active = false;
        var device = heldDevice;
        heldDevice = IntPtr.Zero;
        if (device != IntPtr.Zero) release?.Invoke(device);
        return D3D12FoveatedVrsBridge.StatusOk;
    }

    public int ReadDiagnostics(ref D3D12VrsDiagnostics diag)
    {
        DiagCalls++;
        RequireLibrary();
        if (ThrowMissingDiagnosticsExport) throw new EntryPointNotFoundException("UgevrVrs_ReadDiagnostics");
        if (diag.StructSize != 64u) return D3D12FoveatedVrsBridge.StatusStructSizeMismatch;
        if (diag.AbiVersion != D3D12FoveatedVrsBridge.AbiVersion) return D3D12FoveatedVrsBridge.StatusUnsupportedVersion;
        diag.Preset = ActivePreset;
        diag.Tier2Supported = 1u;
        diag.TileSize = 16u;
        diag.Active = Active ? 1u : 0u;
        diag.InFlightResources = InFlight;
        return D3D12FoveatedVrsBridge.StatusOk;
    }
}
