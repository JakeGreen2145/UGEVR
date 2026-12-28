using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine.Rendering;
using Preset = Ugevr.FoveatedRenderingPreset;

namespace Ugevr
{
    internal sealed class D3D11VrsCamera : IDisposable
    {
        internal readonly struct Lease : IDisposable
        {
            public void Dispose() { }
        }
        internal bool FailBegin;
        internal Lease Begin(UnityEngine.Camera scene, int index, UnityEngine.Matrix4x4 projection,
            UnityEngine.Camera ignoredSibling = null, bool alreadyBegun = false)
        {
            if (FailBegin) throw new ApplicationException("VRS setup failed");
            return default(Lease);
        }
        public void Dispose() { }
    }
}

static class D3D11NvapiVrsChecks
{
    internal sealed class Fake : ID3D11NvapiVrsTransport
    {
        public uint Version = 1;
        public int Inits, Calls, Stops;
        public D3D11VrsEye Input;
        public NvVrsStatus Status;
        public bool CleanupPending, Legacy;
        public uint GetAbiVersion() { return Version; }
        public NvVrsStatus Initialize(IntPtr texture, out uint token, out IntPtr callback)
        {
            ++Inits;
            token = 42;
            callback = new IntPtr(3);
            return Status;
        }
        public NvVrsStatus QueueEye(uint token, ref D3D11VrsEye eye, out int ticket)
        {
            if (token != 42) throw new Exception();
            if (Legacy && eye.Version == 2) { ticket = 0; return NvVrsStatus.InvalidInput; }
            Input = eye;
            ticket = ++Calls * 4;
            return Status;
        }
        public void Shutdown(uint token) { if (token == 42) ++Stops; }
        public bool IsCleanupPending() { return CleanupPending; }
    }

    public static void Run(Action<bool, string> check)
    {
        CheckCameraWiring(check);
        CheckSrpPasses(check);
        foreach (bool d3d12 in new[] { false, true })
        {
            string key = d3d12 ? "UGEVR_D3D12_VRS" : "UGEVR_D3D11_VRS";
            foreach (Preset configured in Enum.GetValues(typeof(Preset)))
            {
                check(FoveatedRenderingConfig.Resolve(configured, d3d12, _ => null) == configured,
                    "Config-only VRS preset " + configured);
                check(FoveatedRenderingConfig.Resolve(configured, d3d12, k => k == key ? "0" : "1") == Preset.Off,
                    "Per-backend disable wins");
                check(FoveatedRenderingConfig.Resolve(configured, d3d12, k => k == key ? "1" : "0") ==
                    (configured == Preset.Off ? Preset.Balanced : configured), "Enable preserves the requested preset");
            }
            check(FoveatedRenderingConfig.Resolve(Preset.Off, d3d12, _ => "invalid") == Preset.Off, "Invalid opt-in");
            check(FoveatedRenderingConfig.Resolve((Preset)99, d3d12, _ => null) == Preset.Off, "Invalid preset");
        }
        // Extended VRS pass resolution (ForwardAlpha + ImageEffectsOpaque + ImageEffects).
        check(!FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Off, _ => "1"),
            "Extended VRS stays off when VRS preset is Off");
        check(!FoveatedRenderingConfig.ResolveExtendedPasses(true, (Preset)99, _ => "1"),
            "Extended VRS rejects invalid preset");
        check(!FoveatedRenderingConfig.ResolveExtendedPasses(false, Preset.Conservative, _ => null) &&
            !FoveatedRenderingConfig.ResolveExtendedPasses(false, Preset.Balanced, _ => null),
            "Conservative and Balanced stay opaque-only by default");
        check(FoveatedRenderingConfig.ResolveExtendedPasses(false, Preset.Performance, _ => null),
            "Performance automatically enables extended VRS passes");
        check(FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Conservative, _ => null) &&
            FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Balanced, _ => null),
            "Explicit config enables extended VRS on Conservative and Balanced");
        check(FoveatedRenderingConfig.ResolveExtendedPasses(false, Preset.Balanced,
            k => k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "1" : null),
            "UGEVR_VRS_EXTENDED_PASSES=1 enables extended passes");
        check(!FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Performance,
            k => k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "0" : null),
            "UGEVR_VRS_EXTENDED_PASSES=0 disables extended passes even under Performance");
        check(!FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Performance,
            k => k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "invalid" : null),
            "Invalid UGEVR_VRS_EXTENDED_PASSES value fails closed");

        // Tiered FoveatedVrsPassScope (OpaqueOnly / SafeExtended / FullExtended) + UGEVR_VRS_PASS_SCOPE precedence.
        FoveatedVrsPassScope parsedScope;
        check(FoveatedRenderingConfig.TryParsePassScope("opaque", out parsedScope) && parsedScope == FoveatedVrsPassScope.OpaqueOnly &&
            FoveatedRenderingConfig.TryParsePassScope(" Safe_Extended ", out parsedScope) && parsedScope == FoveatedVrsPassScope.SafeExtended &&
            FoveatedRenderingConfig.TryParsePassScope("full-extended", out parsedScope) && parsedScope == FoveatedVrsPassScope.FullExtended &&
            FoveatedRenderingConfig.TryParsePassScope("1", out parsedScope) && parsedScope == FoveatedVrsPassScope.SafeExtended &&
            !FoveatedRenderingConfig.TryParsePassScope("turbo", out parsedScope) && parsedScope == FoveatedVrsPassScope.OpaqueOnly,
            "TryParsePassScope parses opaque/safe/full aliases and fails closed on invalid values");
        check(FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.FullExtended, Preset.Off, true, _ => "full") == FoveatedVrsPassScope.OpaqueOnly &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, (Preset)99, true, _ => "1") == FoveatedVrsPassScope.OpaqueOnly,
            "ResolvePassScope returns OpaqueOnly when VRS preset is Off or invalid");
        check(FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, Preset.Balanced, null, _ => null) == FoveatedVrsPassScope.SafeExtended &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.OpaqueOnly, Preset.Conservative, null, _ => null) == FoveatedVrsPassScope.OpaqueOnly &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.FullExtended, Preset.Performance, null, _ => null) == FoveatedVrsPassScope.FullExtended,
            "ResolvePassScope preserves tier defaults when no override or env is set");
        check(FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, Preset.Balanced, false, _ => null) == FoveatedVrsPassScope.OpaqueOnly &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, Preset.Balanced, true, _ => null) == FoveatedVrsPassScope.FullExtended,
            "Explicit FoveatedAlphaAndPostFx override selects FullExtended (true) or opts out to OpaqueOnly (false)");
        check(FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, Preset.Balanced, false,
                k => k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "1" : null) == FoveatedVrsPassScope.FullExtended &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, Preset.Balanced, true,
                k => k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "0" : null) == FoveatedVrsPassScope.OpaqueOnly &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.SafeExtended, Preset.Balanced, true,
                k => k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "bogus" : null) == FoveatedVrsPassScope.OpaqueOnly,
            "UGEVR_VRS_EXTENDED_PASSES maps 1->FullExtended, 0->OpaqueOnly, invalid->OpaqueOnly");
        check(FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.OpaqueOnly, Preset.Balanced, false,
                k => k == FoveatedRenderingConfig.PassScopeEnvironmentKey ? "safe" :
                     k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "1" : null) == FoveatedVrsPassScope.SafeExtended &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.FullExtended, Preset.Performance, true,
                k => k == FoveatedRenderingConfig.PassScopeEnvironmentKey ? "opaque" :
                     k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "1" : null) == FoveatedVrsPassScope.OpaqueOnly &&
            FoveatedRenderingConfig.ResolvePassScope(FoveatedVrsPassScope.FullExtended, Preset.Performance, true,
                k => k == FoveatedRenderingConfig.PassScopeEnvironmentKey ? "invalid" :
                     k == FoveatedRenderingConfig.ExtendedPassesEnvironmentKey ? "1" : null) == FoveatedVrsPassScope.OpaqueOnly,
            "UGEVR_VRS_PASS_SCOPE takes precedence over UGEVR_VRS_EXTENDED_PASSES and fails closed on invalid values");
        check(FoveatedRenderingConfig.ResolveExtendedPasses(false, Preset.Balanced, false,
                k => k == FoveatedRenderingConfig.PassScopeEnvironmentKey ? "full" : null) &&
            !FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Performance, true,
                k => k == FoveatedRenderingConfig.PassScopeEnvironmentKey ? "safe" : null) &&
            !FoveatedRenderingConfig.ResolveExtendedPasses(true, Preset.Performance, true,
                k => k == FoveatedRenderingConfig.PassScopeEnvironmentKey ? "opaque" : null),
            "ResolveExtendedPasses stays consistent with UGEVR_VRS_PASS_SCOPE (only FullExtended sets legacy ExtendedPasses=true)");

        var previousSessionScope = FoveatedRenderingConfig.SessionPassScope;
        try
        {
            FoveatedRenderingConfig.SessionPassScope = null;
            check(FoveatedRenderingConfig.ResolveCameraPassScope(false) == FoveatedVrsPassScope.OpaqueOnly &&
                FoveatedRenderingConfig.ResolveCameraPassScope(true) == FoveatedVrsPassScope.FullExtended,
                "ResolveCameraPassScope defaults to OpaqueOnly/FullExtended when no session scope is set");
            FoveatedRenderingConfig.SessionPassScope = FoveatedVrsPassScope.SafeExtended;
            check(FoveatedRenderingConfig.ResolveCameraPassScope(false) == FoveatedVrsPassScope.SafeExtended &&
                FoveatedRenderingConfig.ResolveCameraPassScope(true) == FoveatedVrsPassScope.FullExtended,
                "ResolveCameraPassScope bridges SafeExtended from resolved session preset");
            FoveatedRenderingConfig.SessionPassScope = FoveatedVrsPassScope.FullExtended;
            check(FoveatedRenderingConfig.ResolveCameraPassScope(false) == FoveatedVrsPassScope.OpaqueOnly,
                "ResolveCameraPassScope never upgrades extendedPasses=false to FullExtended");
            var safePerfSession = new ResolvedSession(new SessionRoute(new[] { "game" }), SrpCoordinatorConfig.Disabled,
                Preset.Performance, false, FoveatedRenderingConfig.DefaultDirtyThreshold, false,
                _ => null, null, null, FoveatedVrsPassScope.SafeExtended);
            check(safePerfSession.Preset == Preset.Performance &&
                safePerfSession.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
                !safePerfSession.ExtendedPasses,
                "ResolvedSession preserves explicit SafeExtended passScope even when foveation preset is Performance");
        }
        finally
        {
            FoveatedRenderingConfig.SessionPassScope = previousSessionScope;
        }
        check(Marshal.SizeOf<D3D11VrsEye>() == 60 && Marshal.OffsetOf<D3D11VrsEye>("Left").ToInt32() == 28,
            "D3D11 VRS eye ABI layout");
        var fake = new Fake();
        check(D3D11NvapiVrsRuntimeHost.TryStart(Preset.Off, true, null, fake) == null &&
            D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, false, null, fake) == null &&
            fake.Inits == 0, "Off and wrong backend skip native calls");
        int ticket;
        var eye = new D3D11VrsEye { Eye = 1, Width = 2048, Height = 1920, GazeValid = 1, X = 0.2f };
        var texture = new IntPtr(1);
        fake.Version = 2;
        using (var bad = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, null, fake))
            check(!bad.QueueEye(texture, ref eye, out ticket) && !bad.IsAvailable && fake.Inits == 0, "ABI mismatch");
        fake.Version = 1;
        var host = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Performance, true, null, fake);
        check(host.QueueEye(texture, ref eye, out ticket) && ticket == 4 && !host.NeedsTexture &&
            fake.Input.Preset == 3 && fake.Input.Size == 60 && fake.Input.Version == 1 && fake.Input.X == eye.X,
            "Forward preset and gaze");
        check(host.TryApplyTier(SrpFoveationTier.Disabled, 0, 0) &&
            !host.QueueEye(texture, ref eye, out ticket) && fake.Calls == 1, "Suspend suppresses native work");
        check(host.TryApplyTier(SrpFoveationTier.Subtle, 0, 0) && host.QueueEye(IntPtr.Zero, ref eye, out ticket) &&
            fake.Input.Preset == 1 && fake.Inits == 1, "Policy resumes without acquiring a second device");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
            if (!host.QueueEye(IntPtr.Zero, ref eye, out ticket)) throw new Exception();
        check(before == GC.GetAllocatedBytesForCurrentThread(), "Zero-allocation queue");
        fake.Status = NvVrsStatus.DeviceLost;
        check(!host.QueueEye(IntPtr.Zero, ref eye, out ticket) && !host.IsAvailable, "Device removal stops host");
        host.Dispose();
        check(fake.Stops == 1, "Single shutdown");
        string diagnostic = null;
        fake.Status = NvVrsStatus.Unsupported;
        using (var unavailable = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, s => diagnostic = s, fake))
            check(!unavailable.QueueEye(texture, ref eye, out ticket) && diagnostic.Contains("Unsupported") &&
                fake.Stops == 1, "Unsupported GPU has diagnostic and no ownership");
        // Verify pending cleanup retains LastCallback after RestoreFailed / Dispose so render-thread retry can finish.
        fake.Status = NvVrsStatus.Ok;
        fake.CleanupPending = true;
        var restoreFailHost = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, null, fake);
        check(restoreFailHost.QueueEye(texture, ref eye, out ticket) && restoreFailHost.LastCallback == new IntPtr(3),
            "Active host records callback");
        fake.Status = NvVrsStatus.RestoreFailed;
        check(!restoreFailHost.QueueEye(IntPtr.Zero, ref eye, out ticket) && !restoreFailHost.IsAvailable &&
            restoreFailHost.IsCleanupPending && restoreFailHost.LastCallback == new IntPtr(3),
            "RestoreFailed disposes host while preserving LastCallback and IsCleanupPending for render-thread retry");
        fake.CleanupPending = false;
        check(!restoreFailHost.IsCleanupPending, "CleanupPending clears once native renderer completes restore");
    }

    static void CheckSrpPasses(Action<bool, string> check)
    {
        var opaque = new D3D11VrsRenderGraphDraws.PassTags(FoveatedVrsPassScope.OpaqueOnly);
        var safe = new D3D11VrsRenderGraphDraws.PassTags(FoveatedVrsPassScope.SafeExtended);
        var extended = new D3D11VrsRenderGraphDraws.PassTags(FoveatedVrsPassScope.FullExtended);
        check(!opaque.IncludeDeferredLighting && !opaque.IncludeTransparent && !opaque.IncludePostFx && !opaque.Extended,
            "OpaqueOnly PassTags excludes deferred lighting, transparent, and post-FX");
        check(safe.IncludeDeferredLighting && !safe.IncludeTransparent && !safe.IncludePostFx && !safe.Extended,
            "SafeExtended PassTags enables deferred lighting while keeping transparent and post-FX full rate");
        check(extended.IncludeDeferredLighting && extended.IncludeTransparent && extended.IncludePostFx && extended.Extended,
            "FullExtended PassTags enables deferred lighting, transparent, and post-FX");
        var draw = new DrawingSettings();
        var opaqueFilter = new FilteringSettings { renderQueueRange = RenderQueueRange.opaque };
        draw.SetShaderPassName(0, new ShaderTagId("UniversalForward"));
        check(D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref opaqueFilter, opaque) &&
            D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref opaqueFilter, safe) &&
            D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref opaqueFilter, extended),
            "Opaque geometry is eligible across OpaqueOnly, SafeExtended, and FullExtended");
        var filter = new FilteringSettings { renderQueueRange = RenderQueueRange.transparent };
        foreach (var name in new[] { "UniversalForward", "Forward", "TransparentBackface" })
        {
            draw.SetShaderPassName(0, new ShaderTagId(name));
            check(!D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref filter, opaque) &&
                !D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref filter, safe) &&
                D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref filter, extended),
                "Transparent " + name + " stays 1x1 in OpaqueOnly/SafeExtended and requires FullExtended");
        }
        draw.SetShaderPassName(0, new ShaderTagId("Forward"));
        filter.renderQueueRange = RenderQueueRange.all;
        check(!D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref filter, extended), "Mixed queues stay full rate");
        filter.renderQueueRange = new RenderQueueRange { lowerBound = 4000, upperBound = 5000 };
        check(!D3D11VrsRenderGraphDraws.IsEligibleSettings(ref draw, ref filter, extended), "Overlay queue stays full rate");
        var context = new ScriptableRenderContext();
        var enable = new CommandBuffer();
        var restore = new CommandBuffer();
        void NestedCamera(int i)
        {
            var scope = D3D11VrsDrawScope.Begin(ref context, enable, restore);
            D3D11VrsDrawScope.RestoreBeforeCamera(ref context);
            scope.Restore(ref context);
        }
        NestedCamera(0);
        NoAllocations.OnCurrentThread(check, 1000, NestedCamera);
        check(context.ExecutedBuffers == 2002 && !D3D11VrsDrawScope.Inside && context.LastBuffer == restore, "Context restored before nested UI");
    }

    static void CheckCameraWiring(Action<bool, string> check, [CallerFilePath] string fixture = "")
    {
        string source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(fixture), "../../src/D3D11VrsCamera.cs"));
        check(source.Contains("ID3D11VrsSrpDraws draws;") &&
            !source.Contains(" D3D11VrsSrpDraws draws;") &&
            source.Contains("[MethodImpl(MethodImplOptions.NoInlining)]") &&
            source.Contains("static ID3D11VrsSrpDraws CreateSrpDraws(FoveatedVrsPassScope scope) => new D3D11VrsSrpDraws(scope);"),
            "Legacy camera resolves the SRP implementation through the no-inline factory with tiered pass scope");

        int gbufferRestore = source.IndexOf("camera.AddCommandBuffer(after, end)", StringComparison.Ordinal);
        int lightingRestore = source.IndexOf("camera.AddCommandBuffer(CameraEvent.AfterLighting, end)", StringComparison.Ordinal);
        int opaqueFxRestore = source.IndexOf("camera.AddCommandBuffer(CameraEvent.AfterImageEffectsOpaque, end)", StringComparison.Ordinal);
        int alphaRestore = source.IndexOf("camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, end)", StringComparison.Ordinal);
        int postFxRestore = source.IndexOf("camera.AddCommandBuffer(CameraEvent.AfterImageEffects, end)", StringComparison.Ordinal);
        int gbufferBegin = source.IndexOf("camera.AddCommandBuffer(before, begin)", StringComparison.Ordinal);
        int lightingBegin = source.IndexOf("camera.AddCommandBuffer(CameraEvent.BeforeLighting, begin)", StringComparison.Ordinal);
        int opaqueFxBegin = source.IndexOf("camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin)", StringComparison.Ordinal);
        int alphaBegin = source.IndexOf("camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, begin)", StringComparison.Ordinal);
        int postFxBegin = source.IndexOf("camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, begin)", StringComparison.Ordinal);
        check(gbufferRestore >= 0 && gbufferRestore < lightingRestore && lightingRestore < opaqueFxRestore &&
            opaqueFxRestore < alphaRestore && alphaRestore < postFxRestore && postFxRestore < gbufferBegin &&
            gbufferBegin < lightingBegin && lightingBegin < opaqueFxBegin && opaqueFxBegin < alphaBegin &&
            alphaBegin < postFxBegin,
            "Built-in VRS registers all 5 restore points strictly before all 5 begin points");
        check(source.Contains("if (deferred && attachSafe) camera.AddCommandBuffer(CameraEvent.AfterLighting, end);") &&
            source.Contains("if (attachSafe) camera.AddCommandBuffer(CameraEvent.AfterImageEffectsOpaque, end);") &&
            source.Contains("if (deferred && attachSafe) camera.AddCommandBuffer(CameraEvent.BeforeLighting, begin);") &&
            source.Contains("if (attachSafe) camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin);") &&
            source.Contains("if (attachFull)"),
            "Built-in VRS gates Lighting (deferred) and ImageEffectsOpaque on SafeExtended while reserving ForwardAlpha/ImageEffects for FullExtended");
        check(source.Contains("camera.RemoveCommandBuffer(before, begin)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, begin)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, begin)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, begin)") &&
            source.Contains("camera.RemoveCommandBuffer(after, end)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.AfterLighting, end)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.AfterImageEffectsOpaque, end)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, end)") &&
            source.Contains("camera.RemoveCommandBuffer(CameraEvent.AfterImageEffects, end)") &&
            source.Contains("attachedScope = FoveatedVrsPassScope.OpaqueOnly;"),
            "Built-in VRS removes all 10 attached CommandBuffers with exception safety and resets scope state");
        check(source.Contains("!UnityValue.Same(scene.rect, new Rect(0, 0, 1, 1))"),
            "D3D11VrsCamera declines full-target shading-rate image on reduced SubRect camera viewports");

        string injectorFfr = File.ReadAllText(Path.Combine(Path.GetDirectoryName(fixture), "../../src/Injector.FoveatedRendering.cs"));
        check(injectorFfr.Contains("UseSrpVrsInstrumentation(srpCamera, activePipeline)") &&
            injectorFfr.Contains("SrpPipelineClassifier.ClassifyAsset(activePipelineAsset)") &&
            !injectorFfr.Contains("CreateD3D11VrsCamera(srpCamera != null)"),
            "General OpenVR SRP routes select SRP VRS instrumentation via active pipeline classification even when srpCamera is null");
        string resolvedSession = File.ReadAllText(Path.Combine(Path.GetDirectoryName(fixture), "../../src/ResolvedSession.cs"));
        check(resolvedSession.Contains("ResolveExtendedPasses(extended, Preset, extendedOverride, read)"),
            "ResolvedSession passes explicit FoveatedAlphaAndPostFx override so Performance opt-outs are respected");
    }
}
