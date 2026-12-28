using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Ugevr;
using static NativeInputFixtures;

static class NativeInputOpenXrSourceChecks
{
    public static void Run(Action<bool, string> assert)
    {
        var transport = new RecordingTransport();
        var xrSource = new OpenXrNativeInputControllerSource();
        var infos = new List<string>();
        var warns = new List<string>();

        // Observe real P/Invoke selection without loading either player DLL.
        bool probing = true, requested = false;
        NativeLibrary.SetDllImportResolver(typeof(NativeInputCoordinatorBridge).Assembly, (library, _, _) =>
        {
            if (!probing) return IntPtr.Zero;
            if (library != "UGEVR.OpenXR.dll") throw new InvalidOperationException("Unexpected OpenXR input host " + library);
            requested = true;
            throw new DllNotFoundException(library);
        });
        NativeInputRuntimeHost Start(string profile) => NativeInputRuntimeHost.TryStart(
            SessionRoute.OpenXr, NativeInputRoutingConfig.Resolve(profile, null), xrSource, null, null, null, hasActions: true);
        assert(Start("disabled") == null && !requested, "Disabled routing skips native input");
        assert(Start("gamepad") == null && requested, "Missing OpenXR host cannot fall back to OpenVR");
        probing = false;

        // 2. Enabled host forwards OpenXR action snapshots, sanitizes non-finite/out-of-range axes, and releases on Clear().
        var activeConfig = NativeInputRoutingConfig.Resolve("gamepad", null);
        var activeHost = new NativeInputRuntimeHost(
            activeConfig,
            new NativeInputCoordinatorBridge(true, transport),
            xrSource,
            infos.Add,
            warns.Add);
        assert(activeHost.Start() && activeHost.Active, "Enabled OpenXR input host starts cleanly");

        xrSource.UpdateFromActionValues(
            true,
            1234567890L,
            true, 0.5f, float.NaN, 1.4f, -0.2f, 2u,
            true, -1.5f, 0.25f, 0.75f, 0.4f, 0u);
        assert(activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenXR host tick 1 succeeds");
        assert(transport.UpdateCalls == 1 && transport.BeginFrameCalls == 1, "Tick forwards controllers and advances Unity frame");
        assert(transport.LastPair.TimestampNs == 1234567890UL, "OpenXR display time forwarded");
        CheckNormalizedHands(assert, "OpenXr", transport.LastPair);

        var openVr = new Valve.VR.VRControllerState_t();
        openVr.rAxis0.y = float.NaN;
        assert(!OpenVrNativeInputControllerSource.TryDecode(openVr, out var rejected) && rejected.Connected == 0,
            "OpenVR rejects a missing stick reading before normalization can manufacture a centered stick");

        // Clearing OpenXR source on session loss/unfocus emits a neutral release once.
        xrSource.Clear();
        assert(activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "Tick after Clear succeeds");
        assert(transport.UpdateCalls == 2 &&
               transport.LastPair.Left.Connected == 0u && transport.LastPair.Right.Connected == 0u,
            "Clear() sends neutral release");

        var pair = transport.LastPair;
        var header = (pair.StructSize, pair.AbiVersion);
        xrSource.UpdateFromActionValues(true, 42, false, 1, 1, 1, 1, 1, true, 1, 1, 1, 1, 1);
        assert(xrSource.TrySampleControllers(ref pair) && pair.Left.Connected == 0 &&
               pair.Left.Trigger == 0 && pair.Left.Buttons == 0 && pair.Right.Connected == 1,
               "A disconnected hand ignores stale actions without releasing the other hand");
        xrSource.UpdateFromActionValues(false, 43, true, 1, 1, 1, 1, 1, true, 1, 1, 1, 1, 1);
        assert(!xrSource.TrySampleControllers(ref pair) && pair.Left.Connected == 0 && pair.Right.Connected == 0 &&
               pair.TimestampNs == 42 && header == (pair.StructSize, pair.AbiVersion),
               "Invalid snapshot releases both hands and preserves ABI header and last sample time");

        // 3. Steady-state 0 B allocation check over 500 OpenXR snapshot updates + ticks.
        xrSource.UpdateFromActionValues(true, 2000000L, true, 0.2f, 0.4f, 0.5f, 0.1f, 0u, true, -0.3f, 0.1f, 0.8f, 0.0f, 1u);
        activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None); // warm
        NoAllocations.OnAnyThread(assert, 500, i =>
        {
            xrSource.UpdateFromActionValues(
                true, 2000000L + i * 11111111L,
                true, 0.2f, 0.4f, 0.5f, 0.1f, 0u,
                true, -0.3f, 0.1f, 0.8f, 0.0f, 1u);
            activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        });

        // 4. Clean teardown resets native coordinator once.
        activeHost.Shutdown("openxr_stop");
        assert(!activeHost.Active && transport.ResetCalls == 1 && transport.Profile == 0u,
            "Shutdown cleanly resets native coordinator");

        // 5. Injector OpenXR startup gate: routing opted in WITHOUT paired OpenXR action route
        //    must refuse startup with a clear diagnostic and zero native calls.
        var gatedTransport = new RecordingTransport();
        var gatedInfos = new List<string>();
        var gatedWarns = new List<string>();
        var gatedSource = new OpenXrNativeInputControllerSource();
        var refused = NativeInputRuntimeHost.TryStart(
            SessionRoute.OpenXr, NativeInputRoutingConfig.Resolve("kbm", null),
            gatedSource, gatedTransport, gatedInfos.Add, gatedWarns.Add, hasActions: false);
        assert(refused == null, "TryStart refuses when OpenXR action route is missing");
        assert(gatedInfos.Count == 0 && gatedWarns.Count == 1 &&
               gatedWarns[0].Contains("NATIVE_INPUT_DISABLED reason=missing_openxr_action_route"),
            "Missing OpenXR action route emits clear refusal diagnostic without NATIVE_INPUT_ENABLED");
        assert(gatedTransport.SetProfileCalls == 0 && gatedTransport.UpdateCalls == 0 && gatedTransport.ResetCalls == 0,
            "Refused startup performs zero native calls");

        var routing = NativeInputRoutingConfig.Resolve("kbm", null);
        assert(NativeInputRuntimeHost.TryStart(SessionRoute.OpenVr, routing, gatedSource, gatedTransport, null, null) == null &&
            NativeInputRuntimeHost.TryStart(SessionRoute.OpenXr, routing, new FakeControllerSource(), gatedTransport,
                null, null, hasActions: true) == null && gatedTransport.SetProfileCalls == 0,
            "Mismatched controller sources never claim a native bridge");
        var mailbox = new RecordingTransport();
        var v5 = NativeInputRuntimeHost.TryStart(SessionRoute.V5, routing, gatedSource, mailbox, null, null);
        assert(v5?.Active == true && mailbox.SetProfileCalls == 1, "V5 may acquire input before enabling its action mailbox");
        assert(NativeInputRuntimeHost.TryRelease(ref v5, "v5_stop", null) && v5 == null && mailbox.ResetCalls == 1,
            "V5 mailbox uses common release");

        // With paired OpenXR action route present, TryStart activates cleanly.
        var started = NativeInputRuntimeHost.TryStart(
            SessionRoute.OpenXr, NativeInputRoutingConfig.Resolve("kbm", null),
            gatedSource, gatedTransport, gatedInfos.Add, gatedWarns.Add, hasActions: true);
        assert(started != null && started.Active && gatedTransport.SetProfileCalls == 1,
            "TryStart activates when OpenXR action route is present");
        started.Shutdown("openxr_stop");
        assert(gatedTransport.ResetCalls == 1, "Started host resets on shutdown");
    }
}
