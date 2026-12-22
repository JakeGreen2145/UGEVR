using System;
using System.Collections.Generic;
using UnityEngine;
using Ugevr;

static class SrpOverlayStackStereoCoordinatorChecks
{
    enum MockCameraRenderType { Base = 0, Overlay = 1 }

    sealed class MockUrpCameraData
    {
        public MockCameraRenderType renderType;
        public List<Camera> cameraStack = new List<Camera>();
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_OVERLAY_STEREO=1 enables it
        var defaultCfg = SrpOverlayStackStereoConfig.Resolve(false, _ => null);
        check(!defaultCfg.Enabled && defaultCfg.MaxOverlays == SrpOverlayStackStereoConfig.DefaultMaxOverlays,
            "SrpOverlayStackStereoConfig defaults to disabled");

        var envOnCfg = SrpOverlayStackStereoConfig.Resolve(
            false,
            k => k == SrpOverlayStackStereoConfig.EnvEnableOverlayStereo ? "1" : null,
            maxOverlays: 4);
        check(envOnCfg.Enabled && envOnCfg.MaxOverlays == 4,
            "UGEVR_SRP_OVERLAY_STEREO=1 enables SrpOverlayStackStereoConfig");

        check(SrpOverlayStackStereoCoordinator.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when disabled (zero cost)");

        // Set up URP Base + 2 active Overlays + 1 disabled Overlay
        var baseCam = new Camera { enabled = true, depth = 0f };
        var ov1 = new Camera { enabled = true, depth = 1f };
        ov1.transform.position = new Vector3(1f, 2f, 3f);
        ov1.transform.rotation = new Quaternion(0f, 0f, 0f, 1f);
        var ov2 = new Camera { enabled = true, depth = 2f };
        ov2.transform.position = new Vector3(4f, 5f, 6f);
        ov2.transform.rotation = new Quaternion(0f, 0.5f, 0f, 0.866f);
        var ov2CustomProj = new Matrix4x4 { Marker = 77 };
        ov2.projectionMatrix = ov2CustomProj; // Custom non-automatic projection

        var ovDisabled = new Camera { enabled = false, depth = 3f };
        ovDisabled.transform.position = new Vector3(9f, 9f, 9f);

        var urpMap = new Dictionary<Camera, object>();
        var baseData = new MockUrpCameraData
        {
            renderType = MockCameraRenderType.Base,
            cameraStack = new List<Camera> { ov1, ovDisabled, ov2 }
        };
        urpMap[baseCam] = baseData;
        urpMap[ov1] = new MockUrpCameraData { renderType = MockCameraRenderType.Overlay };
        urpMap[ov2] = new MockUrpCameraData { renderType = MockCameraRenderType.Overlay };
        urpMap[ovDisabled] = new MockUrpCameraData { renderType = MockCameraRenderType.Overlay };

        var classifier = new SrpCameraStackClassifier(
            typeof(MockUrpCameraData),
            cam => urpMap.TryGetValue(cam, out var d) ? d : null);

        var leftEyePos = new Vector3(-0.032f, 1.6f, 0.1f);
        var leftEyeRot = new Quaternion(0f, 0.1f, 0f, 0.995f);
        var leftEyeProj = new Matrix4x4 { Marker = 101 };
        var rightEyePos = new Vector3(+0.032f, 1.6f, 0.1f);
        var rightEyeRot = new Quaternion(0f, -0.1f, 0f, 0.995f);
        var rightEyeProj = new Matrix4x4 { Marker = 202 };

        // 2. Disabled coordinator is a zero-mutation no-op
        var disabledCoord = new SrpOverlayStackStereoCoordinator(SrpOverlayStackStereoConfig.Disabled, classifier);
        using (var s = disabledCoord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj))
        {
            check(!s.Active && UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)),
                "Disabled coordinator returns inactive scope and mutates no overlays");
        }

        // 3. Base + 2 active Overlays (with 1 disabled overlay skipped): apply & exact reverse restore
        var coord = new SrpOverlayStackStereoCoordinator(new SrpOverlayStackStereoConfig(true, maxOverlays: 2), classifier);
        using (var s = coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj))
        {
            check(s.Active && s.ConfiguredOverlayCount == 2 && s.RequiredOverlayCount == 2 && !s.Overflowed,
                "Base + 2 active overlays configures both and skips disabled overlay");
            check(UnityValue.Same(ov1.transform.position, leftEyePos) &&
                  UnityValue.Same(ov1.transform.rotation, leftEyeRot) &&
                  ov1.projectionMatrix.Marker == 101 && !ov1.AutomaticProjection,
                "Overlay 1 receives left-eye pose and projection");
            check(UnityValue.Same(ov2.transform.position, leftEyePos) &&
                  UnityValue.Same(ov2.transform.rotation, leftEyeRot) &&
                  ov2.projectionMatrix.Marker == 101,
                "Overlay 2 receives left-eye pose and projection");
            check(UnityValue.Same(ovDisabled.transform.position, new Vector3(9f, 9f, 9f)),
                "Disabled overlay is untouched");
        }
        check(!coord.IsInScope &&
              UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)) &&
              ov1.AutomaticProjection && ov1.AutomaticView &&
              UnityValue.Same(ov2.transform.position, new Vector3(4f, 5f, 6f)) &&
              !ov2.AutomaticProjection && ov2.projectionMatrix.Marker == 77 && ov2.AutomaticView,
            "Dispose restores automatic projection on ov1 and custom projection on ov2 cleanly");

        // 4. Stale copied EyeScope.Dispose() cannot end a later active scope
        var s1 = coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj);
        var staleCopy = s1;
        s1.Dispose();
        using (var s2 = coord.BeginEye(baseCam, rightEyePos, rightEyeRot, rightEyeProj))
        {
            staleCopy.Dispose(); // Must be a complete no-op!
            check(coord.IsInScope && UnityValue.Same(ov1.transform.position, rightEyePos) && ov1.projectionMatrix.Marker == 202,
                "Stale copied EyeScope.Dispose() does NOT end later active scope");
        }
        check(!coord.IsInScope && UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)),
            "Second scope restored cleanly");

        // 5. Destroyed overlay mid-frame: skipped cleanly on Dispose without throwing
        var ovDestroyed = new Camera { enabled = true, depth = 4f };
        ovDestroyed.transform.position = new Vector3(7f, 8f, 9f);
        urpMap[ovDestroyed] = new MockUrpCameraData { renderType = MockCameraRenderType.Overlay };
        baseData.cameraStack = new List<Camera> { ov1, ovDestroyed };
        using (var s = coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj))
        {
            check(s.Active && s.ConfiguredOverlayCount == 2, "Destroyed-mid-frame fixture started with 2 overlays");
            UnityEngine.Object.Destroy(ovDestroyed); // Destroyed mid-frame while scope is active!
        }
        check(!coord.IsInScope &&
              UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)) &&
              coord.ReadDiagnostics().DestroyedOverlaysSkipped == 1,
            "Destroyed overlay mid-frame is skipped safely on Dispose while surviving overlay restores cleanly");

        // Restore Base + 2 overlays
        baseData.cameraStack = new List<Camera> { ov1, ovDisabled, ov2 };

        // 6. Stack overflow refusal: 3 active overlays with MaxOverlays=2 -> fails closed with ZERO mutations!
        var ov3 = new Camera { enabled = true, depth = 5f };
        ov3.transform.position = new Vector3(10f, 11f, 12f);
        urpMap[ov3] = new MockUrpCameraData { renderType = MockCameraRenderType.Overlay };
        baseData.cameraStack.Add(ov3);
        using (var s = coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj))
        {
            check(!s.Active && s.Overflowed && s.RequiredOverlayCount == 3 && s.ConfiguredOverlayCount == 0 &&
                  !coord.IsInScope &&
                  UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)) &&
                  UnityValue.Same(ov2.transform.position, new Vector3(4f, 5f, 6f)) &&
                  UnityValue.Same(ov3.transform.position, new Vector3(10f, 11f, 12f)) &&
                  coord.ReadDiagnostics().StackOverflows == 1,
                "Stack overflow fails closed with zero partial mutations and records StackOverflows=1");
        }
        baseData.cameraStack.Remove(ov3);

        // 7. Mutate-then-throw on overlay 2 rolls back BOTH overlay 2 and overlay 1 in reverse order
        bool throwOnOv2Proj = true;
        ov2.ProjectionSetter = m =>
        {
            if (m.Marker == 101 && throwOnOv2Proj)
            {
                throwOnOv2Proj = false;
                throw new InvalidOperationException("Simulated ov2 projection fault");
            }
        };
        bool primaryThrew = false;
        try
        {
            coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj);
        }
        catch (InvalidOperationException ex)
        {
            primaryThrew = ex.Message.IndexOf("ov2 projection fault", StringComparison.Ordinal) >= 0;
        }
        ov2.ProjectionSetter = null;
        check(primaryThrew && !coord.IsInScope &&
              UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)) &&
              ov1.AutomaticProjection &&
              UnityValue.Same(ov2.transform.position, new Vector3(4f, 5f, 6f)) &&
              ov2.projectionMatrix.Marker == 77 &&
              coord.ReadDiagnostics().RollbacksPerformed == 1 &&
              coord.ReadDiagnostics().RollbackFailures == 0,
            "Overlay 2 setup fault rolls back both overlay 2 and overlay 1 cleanly");

        // 8. Double-throw rollback preservation: ov2 setup throws AND ov2 restore ALSO throws ->
        //    ov1 STILL restores cleanly AND SrpOverlayStereoRollbackException preserves BOTH exceptions!
        bool dblPrimary = true;
        bool dblRestore = true;
        ov2.ProjectionSetter = m =>
        {
            if (m.Marker == 101 && dblPrimary)
            {
                dblPrimary = false;
                throw new InvalidOperationException("Simulated ov2 primary fault");
            }
            if (m.Marker == 77 && !dblPrimary && dblRestore)
            {
                dblRestore = false;
                throw new InvalidOperationException("Simulated ov2 rollback restore fault");
            }
        };
        SrpOverlayStereoRollbackException rbEx = null;
        try
        {
            coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj);
        }
        catch (SrpOverlayStereoRollbackException ex)
        {
            rbEx = ex;
        }
        ov2.ProjectionSetter = null;
        ov2.projectionMatrix = ov2CustomProj; // Restore fixture state after intentional rollback fault
        check(rbEx != null &&
              rbEx.PrimaryException != null &&
              rbEx.RollbackException != null &&
              rbEx.PrimaryException.Message.IndexOf("ov2 primary fault", StringComparison.Ordinal) >= 0 &&
              rbEx.RollbackException.Message.IndexOf("ov2 rollback restore fault", StringComparison.Ordinal) >= 0 &&
              !coord.IsInScope &&
              UnityValue.Same(ov1.transform.position, new Vector3(1f, 2f, 3f)) &&
              ov1.AutomaticProjection &&
              UnityValue.Same(ov2.transform.position, new Vector3(4f, 5f, 6f)) &&
              coord.ReadDiagnostics().RollbackFailures == 1,
            "Double-throw preserves SrpOverlayStereoRollbackException (primary + rollback) while still restoring ov1 and ov2 transform");

        // 9. Diagnostics formatting check
        string diagLine = coord.ReadDiagnostics().FormatDiagnostic();
        check(diagLine.IndexOf("SRP_OVERLAY_STEREO", StringComparison.Ordinal) == 0 &&
              diagLine.IndexOf("overflows=1", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("rollbackFailures=1", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic emits structured SRP_OVERLAY_STEREO telemetry");

        // 10. Zero-allocation steady state across 1,000 stereo pairs (2,000 eyes)
        coord.ResetStats();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int p = 0; p < 1000; ++p)
        {
            using (var left = coord.BeginEye(baseCam, leftEyePos, leftEyeRot, leftEyeProj))
            {
                if (!left.Active || left.ConfiguredOverlayCount != 2 || ov1.projectionMatrix.Marker != 101)
                    throw new InvalidOperationException("Unexpected left-eye overlay state in 0-alloc loop");
            }
            using (var right = coord.BeginEye(baseCam, rightEyePos, rightEyeRot, rightEyeProj))
            {
                if (!right.Active || right.ConfiguredOverlayCount != 2 || ov1.projectionMatrix.Marker != 202)
                    throw new InvalidOperationException("Unexpected right-eye overlay state in 0-alloc loop");
            }
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 1,000 stereo pairs (2,000 eyes) in SrpOverlayStackStereoCoordinator, got " + (after - before));
        var steadyDiag = coord.ReadDiagnostics();
        check(steadyDiag.ScopesStarted == 2000 && steadyDiag.OverlaysConfigured == 4000,
            "Exact 2,000 eye scopes and 4,000 overlay configurations tracked in diagnostics");
    }
}
