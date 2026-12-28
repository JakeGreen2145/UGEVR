using System;
using System.Runtime.InteropServices;
using Ugevr;
using static NativeInputFixtures;

static class NativeInputCoordinatorBridgeChecks
{
    public static void Run(Action<bool, string> assert)
    {
        // 1. Exact ABI struct-size parity with UniversalNativeInputAbi.h.
        assert(Marshal.SizeOf(typeof(NativeInputHandState)) == 32, "NativeInputHandState ABI size == 32");
        assert(Marshal.SizeOf(typeof(NativeInputControllerPair)) == 80, "NativeInputControllerPair ABI size == 80");
        assert(Marshal.SizeOf(typeof(NativeInputSixDofOwnership)) == 16, "NativeInputSixDofOwnership ABI size == 16");
        assert(Marshal.SizeOf(typeof(NativeInputDiagnostics)) == 48, "NativeInputDiagnostics ABI size == 48");

        // 2. Env opt-in defaults to OFF (fail-closed).
        CheckOptIn(assert, NativeInputCoordinatorBridge.OptInEnvironmentKey, NativeInputCoordinatorBridge.IsEnvOptInEnabled);

        // 3. Disabled bridge fails closed without calling transport.
        var fake = new RecordingTransport();
        var disabled = new NativeInputCoordinatorBridge(false, fake);
        var pair = new NativeInputControllerPair();
        NativeInputDiagnostics diag;
        assert(!disabled.Available, "Disabled bridge is not available");
        assert(!disabled.SetRoutingProfile(NativeInputRoutingProfile.GamepadFirst), "Disabled SetRoutingProfile fails closed");
        assert(!disabled.SetSixDofOwnership(NativeInputSixDofFlags.RightHandAttached), "Disabled SetSixDofOwnership fails closed");
        assert(!disabled.UpdateVrControllers(ref pair, 0.016f), "Disabled UpdateVrControllers fails closed");
        assert(!disabled.BeginUnityFrame(0.016f), "Disabled BeginUnityFrame fails closed");
        assert(!disabled.TryReadDiagnostics(out diag), "Disabled TryReadDiagnostics fails closed");
        assert(fake.UpdateCalls == 0 && fake.BeginFrameCalls == 0, "Disabled bridge performs zero native calls");

        // 4. Opt-in bridge marshals structs, routes 6DOF ownership, and reads diagnostics.
        var active = new NativeInputCoordinatorBridge(true, fake);
        assert(active.Available, "Opt-in bridge is available");
        assert(active.SetRoutingProfile(NativeInputRoutingProfile.KeyboardMouseOnly), "SetRoutingProfile succeeds");
        assert(active.SetSixDofOwnership(NativeInputSixDofFlags.RightHandAttached | NativeInputSixDofFlags.ManagedRightTrigger),
            "SetSixDofOwnership succeeds");
        assert(active.UpdateVrControllers(ref pair, 0.016f), "UpdateVrControllers succeeds");
        assert(active.BeginUnityFrame(0.016f), "BeginUnityFrame succeeds");
        assert(active.TryReadDiagnostics(out diag), "TryReadDiagnostics succeeds");
        assert(diag.Profile == (uint)NativeInputRoutingProfile.KeyboardMouseOnly && diag.PendingRawInputEvents == 1ul,
            "Diagnostics round-trip matches native transport");
        active.Reset();
        assert(fake.ResetCalls == 1, "Reset forwarded to native transport");

        // 5. Non-zero ABI status propagates LastStatus and fails closed without latching DLL missing.
        fake.ReturnStatus = -2;
        assert(!active.SetRoutingProfile(NativeInputRoutingProfile.GamepadFirst), "Non-zero ABI status returns false");
        assert(active.LastStatus == -2 && active.Available, "Non-zero ABI status preserves availability");
        fake.ReturnStatus = 0;

        // 6. Missing native DLL latches unavailable/fail-closed with zero unhandled exceptions.
        fake.ThrowOnCall = true;
        assert(!active.SetRoutingProfile(NativeInputRoutingProfile.GamepadFirst), "DllNotFoundException fails closed");
        assert(!active.Available && active.LastStatus == -5, "Missing DLL latches unavailable");
        assert(!active.BeginUnityFrame(0.016f), "Subsequent calls after missing DLL stay no-op");
    }
}
