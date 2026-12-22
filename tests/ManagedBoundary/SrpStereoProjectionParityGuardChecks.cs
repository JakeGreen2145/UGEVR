using System;
using UnityEngine;
using Ugevr;

static class SrpStereoProjectionParityGuardChecks
{
    static Matrix4x4 IdentityMatrix()
    {
        var m = new Matrix4x4();
        m[0, 0] = 1f;
        m[1, 1] = 1f;
        m[2, 2] = 1f;
        m[3, 3] = 1f;
        return m;
    }

    static Matrix4x4 TranslationViewMatrix(float tx, float ty, float tz)
    {
        var m = IdentityMatrix();
        m[0, 3] = tx;
        m[1, 3] = ty;
        m[2, 3] = tz;
        return m;
    }

    static Camera CreateEyeCamera(Matrix4x4 proj, Matrix4x4 view, float near, float far, Vector3 worldPos)
    {
        var cam = new Camera
        {
            enabled = true,
            nearClipPlane = near,
            farClipPlane = far,
            projectionMatrix = proj,
            worldToCameraMatrix = view
        };
        cam.transform.localPosition = worldPos;
        return cam;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_PROJECTION_PARITY_GUARD=1 enables it
        var defaultCfg = SrpStereoProjectionParityConfig.Resolve(false, getEnv: _ => null);
        check(!defaultCfg.Enabled &&
              Math.Abs(defaultCfg.ClipPlaneEpsilon - SrpStereoProjectionParityConfig.DefaultClipPlaneEpsilon) < 1e-6f &&
              Math.Abs(defaultCfg.MinBaselineMeters - SrpStereoProjectionParityConfig.DefaultMinBaselineMeters) < 1e-6f &&
              Math.Abs(defaultCfg.MaxBaselineMeters - SrpStereoProjectionParityConfig.DefaultMaxBaselineMeters) < 1e-6f,
            "SrpStereoProjectionParityConfig defaults to disabled with standard tolerances");

        var envOnCfg = SrpStereoProjectionParityConfig.Resolve(
            false,
            getEnv: k => k == SrpStereoProjectionParityConfig.EnvEnableProjectionParityGuard ? "1" : null);
        check(envOnCfg.Enabled,
            "UGEVR_SRP_PROJECTION_PARITY_GUARD=1 enables SrpStereoProjectionParityConfig");

        check(SrpStereoProjectionParityGuard.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when SrpStereoProjectionParityConfig is disabled");

        var unityGuard = SrpStereoProjectionParityGuard.CreateForUnity(envOnCfg);
        check(unityGuard != null && unityGuard.Enabled,
            "CreateForUnity returns enabled guard when UGEVR_SRP_PROJECTION_PARITY_GUARD=1");

        // Symmetric and asymmetric VR frustum matrices (near=0.1, far=1000)
        Matrix4x4 symProj = Matrix4x4.Frustum(-0.1f, 0.1f, -0.1f, 0.1f, 0.1f, 1000f);
        Matrix4x4 asymLeftProj = Matrix4x4.Frustum(-0.12f, 0.08f, -0.11f, 0.09f, 0.1f, 1000f);
        Matrix4x4 asymRightProj = Matrix4x4.Frustum(-0.08f, 0.12f, -0.11f, 0.09f, 0.1f, 1000f);
        Matrix4x4 leftView = TranslationViewMatrix(0.032f, 0f, 0f);
        Matrix4x4 rightView = TranslationViewMatrix(-0.032f, 0f, 0f);
        var leftPos = new Vector3(-0.032f, 1.6f, 0f);
        var rightPos = new Vector3(0.032f, 1.6f, 0f);

        var leftCam = CreateEyeCamera(asymLeftProj, leftView, 0.1f, 1000f, leftPos);
        var rightCam = CreateEyeCamera(asymRightProj, rightView, 0.1f, 1000f, rightPos);

        // 2. Disabled guard allocates 0 B across 1,000 checks
        var disabledGuard = new SrpStereoProjectionParityGuard(SrpStereoProjectionParityConfig.Disabled);
        var disRes = disabledGuard.ValidateCameras(leftCam, rightCam, 1.0f);
        check(disRes.Status == SrpStereoProjectionParityStatus.Disabled && disabledGuard.ReadDiagnostics().TotalChecks == 0,
            "Disabled SrpStereoProjectionParityGuard returns Disabled with zero checks counted");

        long beforeDis = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r = disabledGuard.ValidateCameras(leftCam, rightCam, 1.0f);
            if (r.Status != SrpStereoProjectionParityStatus.Disabled)
                throw new InvalidOperationException("Unexpected status from disabled projection parity guard");
        }
        long afterDis = GC.GetAllocatedBytesForCurrentThread();
        check(afterDis == beforeDis,
            "Disabled SrpStereoProjectionParityGuard allocates 0 B across 1,000 checks, got " + (afterDis - beforeDis));

        // 3. Valid symmetric & asymmetric VR frustum matrices pass + 0 B across 1,000 steady-state checks
        var guard = new SrpStereoProjectionParityGuard(envOnCfg);

        var symOk = guard.ValidateMatrices(symProj, symProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f, true, leftPos, rightPos, 1.0f);
        check(symOk.IsOk &&
              symOk.BaselineChecked &&
              Math.Abs(symOk.BaselineMeters - 0.064f) < 1e-4f &&
              symOk.LeftFocalX > 0f && symOk.RightFocalY > 0f,
            "Valid symmetric VR frustum with 64 mm IPD passes");

        var asymOk = guard.ValidateCameras(leftCam, rightCam, 1.0f);
        check(asymOk.IsOk &&
              asymOk.BaselineChecked &&
              Math.Abs(asymOk.BaselineMeters - 0.064f) < 1e-4f,
            "Valid asymmetric VR frustum cameras with 64 mm IPD pass");

        long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r = guard.ValidateCameras(leftCam, rightCam, 1.0f);
            if (!r.IsOk)
                throw new InvalidOperationException("Expected steady-state stereo projection check to pass");
        }
        long afterSteady = GC.GetAllocatedBytesForCurrentThread();
        check(afterSteady == beforeSteady,
            "Expected 0 B allocated across 1,000 stereo projection parity checks, got " + (afterSteady - beforeSteady));

        // 4. NaN / Inf projection & view matrices rejected
        Matrix4x4 nanProj = asymLeftProj;
        nanProj[0, 2] = float.NaN;
        var nanProjRes = guard.ValidateMatrices(nanProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f);
        check(nanProjRes.Status == SrpStereoProjectionParityStatus.InvalidMatrix &&
              (nanProjRes.Flags & SrpStereoProjectionParityFlags.NonFiniteProjectionMatrix) != 0,
            "NaN projection matrix rejected with NonFiniteProjectionMatrix");

        Matrix4x4 infView = rightView;
        infView[1, 3] = float.PositiveInfinity;
        var infViewRes = guard.ValidateMatrices(asymLeftProj, asymRightProj, leftView, infView, 0.1f, 1000f, 0.1f, 1000f);
        check(infViewRes.Status == SrpStereoProjectionParityStatus.InvalidMatrix &&
              (infViewRes.Flags & SrpStereoProjectionParityFlags.NonFiniteViewMatrix) != 0,
            "Infinity view matrix rejected with NonFiniteViewMatrix");

        // 5. Mismatched & invalid near/far clip planes rejected
        var clipMismatch = guard.ValidateMatrices(asymLeftProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.25f, 1000f);
        check(clipMismatch.Status == SrpStereoProjectionParityStatus.ClipPlaneMismatch &&
              (clipMismatch.Flags & SrpStereoProjectionParityFlags.ClipPlaneMismatch) != 0,
            "Mismatched Left/Right nearClipPlane rejected with ClipPlaneMismatch");

        var invertedClip = guard.ValidateMatrices(asymLeftProj, asymRightProj, leftView, rightView, 10f, 5f, 10f, 5f);
        check(invertedClip.Status == SrpStereoProjectionParityStatus.ClipPlaneMismatch &&
              (invertedClip.Flags & SrpStereoProjectionParityFlags.InvalidClipPlanes) != 0,
            "Inverted near >= far clip planes rejected with InvalidClipPlanes");

        // 6. Zero / negative focal scale & degenerate determinant rejected
        Matrix4x4 negFocalProj = asymLeftProj;
        negFocalProj[0, 0] = -1.0f;
        var negFocalRes = guard.ValidateMatrices(negFocalProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f);
        check(negFocalRes.Status == SrpStereoProjectionParityStatus.FocalOrDeterminantInvalid &&
              (negFocalRes.Flags & SrpStereoProjectionParityFlags.InvalidFocalScale) != 0,
            "Negative focal scale rejected with InvalidFocalScale");

        Matrix4x4 zeroFocalProj = asymLeftProj;
        zeroFocalProj[1, 1] = 0f;
        var zeroFocalRes = guard.ValidateMatrices(zeroFocalProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f);
        check(zeroFocalRes.Status == SrpStereoProjectionParityStatus.FocalOrDeterminantInvalid &&
              (zeroFocalRes.Flags & SrpStereoProjectionParityFlags.InvalidFocalScale) != 0 &&
              (zeroFocalRes.Flags & SrpStereoProjectionParityFlags.DegenerateProjectionDeterminant) != 0,
            "Zero focal scale rejected with InvalidFocalScale and DegenerateProjectionDeterminant");

        Matrix4x4 singularView = new Matrix4x4();
        var singularViewRes = guard.ValidateMatrices(asymLeftProj, asymRightProj, singularView, rightView, 0.1f, 1000f, 0.1f, 1000f);
        check(singularViewRes.Status == SrpStereoProjectionParityStatus.FocalOrDeterminantInvalid &&
              (singularViewRes.Flags & SrpStereoProjectionParityFlags.DegenerateViewDeterminant) != 0,
            "Singular view matrix rejected with DegenerateViewDeterminant");

        // 7. Degenerate / out-of-range inter-eye baseline rejected
        var zeroBaseline = guard.ValidateMatrices(asymLeftProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f, true, leftPos, leftPos);
        check(zeroBaseline.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
              (zeroBaseline.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0,
            "Zero inter-eye baseline rejected with InvalidBaselineDistance");

        var hugeBaseline = guard.ValidateMatrices(asymLeftProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f, true, leftPos, new Vector3(2.0f, 1.6f, 0f));
        check(hugeBaseline.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
              (hugeBaseline.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0,
            "Excessive inter-eye baseline (>200 mm) rejected with InvalidBaselineDistance");

        var nanBaseline = guard.ValidateMatrices(asymLeftProj, asymRightProj, leftView, rightView, 0.1f, 1000f, 0.1f, 1000f, true, new Vector3(float.NaN, 0f, 0f), rightPos);
        check(nanBaseline.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
              (nanBaseline.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0,
            "NaN eye world position rejected with InvalidBaselineDistance");

        // 7b. Same physical 64 mm IPD validated consistently at two world scales (1 unit/m and 100 units/m = cm)
        var cmLeftCam = CreateEyeCamera(asymLeftProj, leftView, 0.1f, 1000f, new Vector3(-3.2f, 160f, 0f));
        var cmRightCam = CreateEyeCamera(asymRightProj, rightView, 0.1f, 1000f, new Vector3(3.2f, 160f, 0f));
        var cmScaleOk = guard.ValidateCameras(cmLeftCam, cmRightCam, 100.0f);
        check(cmScaleOk.IsOk &&
              cmScaleOk.BaselineChecked &&
              Math.Abs(cmScaleOk.BaselineMeters - 0.064f) < 1e-4f,
            "Same physical 64 mm IPD passes at 100 units/m (cm) world scale");

        var cmWrongScale = guard.ValidateCameras(cmLeftCam, cmRightCam, 1.0f);
        check(cmWrongScale.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
              (cmWrongScale.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0,
            "CM-scale camera positions fail when checked with 1 unit/m scale");

        var zeroScaleRes = guard.ValidateCameras(leftCam, rightCam, 0f);
        var nanScaleRes = guard.ValidateCameras(leftCam, rightCam, float.NaN);
        check(zeroScaleRes.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
              (zeroScaleRes.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0 &&
              nanScaleRes.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
              (nanScaleRes.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0,
            "Non-positive or NaN worldUnitsPerMeter fails closed with InvalidBaselineDistance");

        // 8. Null / destroyed camera fails closed
        var nullCamRes = guard.ValidateCameras(null, rightCam, 1.0f);
        check(nullCamRes.Status == SrpStereoProjectionParityStatus.InvalidCamera &&
              (nullCamRes.Flags & SrpStereoProjectionParityFlags.NullOrDestroyedCamera) != 0,
            "Null eye camera rejected with NullOrDestroyedCamera");

        var destroyedCam = CreateEyeCamera(asymRightProj, rightView, 0.1f, 1000f, rightPos);
        UnityEngine.Object.Destroy(destroyedCam);
        var destroyedRes = guard.ValidateCameras(leftCam, destroyedCam, 1.0f);
        check(destroyedRes.Status == SrpStereoProjectionParityStatus.InvalidCamera &&
              (destroyedRes.Flags & SrpStereoProjectionParityFlags.NullOrDestroyedCamera) != 0,
            "Destroyed eye camera rejected with NullOrDestroyedCamera");

        // 9. Diagnostics counters, FormatDiagnostic, and ResetStats
        var diag = guard.ReadDiagnostics();
        check(diag.Enabled &&
              diag.TotalChecks == 1018 &&
              diag.OkCount == 1003 &&
              diag.InvalidMatrixCount == 2 &&
              diag.ClipPlaneMismatchCount == 2 &&
              diag.FocalOrDeterminantInvalidCount == 3 &&
              diag.BaselineInvalidCount == 6 &&
              diag.InvalidCameraCount == 2,
            "SrpStereoProjectionParityDiagnostics counters match exact validation counts (total=" + diag.TotalChecks +
            " ok=" + diag.OkCount + " mat=" + diag.InvalidMatrixCount +
            " clip=" + diag.ClipPlaneMismatchCount + " focalDet=" + diag.FocalOrDeterminantInvalidCount +
            " base=" + diag.BaselineInvalidCount + " cam=" + diag.InvalidCameraCount + ")");

        string formatted = diag.FormatDiagnostic();
        check(formatted.IndexOf("SRP_PROJECTION_PARITY_GUARD enabled=true", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("status=InvalidCamera", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("badMatrix=2", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("clipMismatch=2", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("badFocalDet=3", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("badBaseline=6", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("badCamera=2", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic includes expected structured fields");

        guard.ResetStats();
        var afterReset = guard.ReadDiagnostics();
        check(afterReset.TotalChecks == 0 && afterReset.OkCount == 0 && afterReset.InvalidCameraCount == 0,
            "ResetStats zeroes all diagnostic counters");

        // 10. SrpCoordinatorRuntimeHost opt-in wiring, diagnostics, 0 B steady-state,
        //     two-world-scale pass-through, post-EndPair retention, reentrant Dispose(),
        //     and Dispose()/TripFault() clearing.
        var hostDefaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(!hostDefaultCfg.EnableProjectionParityGuard,
            "SrpCoordinatorConfig defaults EnableProjectionParityGuard to false");

        var hostEnvOnCfg = SrpCoordinatorConfig.Resolve(
            true,
            false,
            false,
            false,
            k => k == SrpCoordinatorConfig.EnvEnableProjectionParityGuard ? "1" : null);
        check(hostEnvOnCfg.EnableProjectionParityGuard,
            "UGEVR_SRP_PROJECTION_PARITY_GUARD=1 enables SrpCoordinatorConfig.EnableProjectionParityGuard");

        using (var unityOff = SrpCoordinatorRuntimeHost.CreateForUnity(hostDefaultCfg))
        using (var unityOn = SrpCoordinatorRuntimeHost.CreateForUnity(hostEnvOnCfg))
        {
            check(unityOff != null && unityOff.ProjectionParityGuard == null &&
                  unityOn != null && unityOn.ProjectionParityGuard != null && unityOn.ProjectionParityGuard.Enabled,
                "CreateForUnity leaves ProjectionParityGuard null when disabled and wires it when enabled");
        }

        var targets = new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            CameraType = typeof(Camera)
        };
        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0.0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(0.032, 1.6, 0.0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

        // 10a. Disabled-by-default host: 0 B across 200 pairs, ProjectionParityGuard == null
        using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(hostDefaultCfg, targets))
        {
            SrpStereoProjectionParityResult offRes;
            using (var p0 = hostOff.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                check(!hostOff.TryCheckPairStereoProjectionParity(leftCam, rightCam, out offRes) &&
                      offRes.Status == SrpStereoProjectionParityStatus.Disabled &&
                      hostOff.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Disabled &&
                      hostOff.ProjectionParityChecks == 0,
                    "Disabled host refuses TryCheckPairStereoProjectionParity with zero checks");
            }
            long beforeHostOff = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 2; f < 202; ++f)
            {
                using (var p = hostOff.BeginPair(f, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    if (hostOff.TryCheckPairStereoProjectionParity(leftCam, rightCam, 1.0f, out offRes))
                        throw new InvalidOperationException("Disabled projection parity host must return false");
                }
            }
            long afterHostOff = GC.GetAllocatedBytesForCurrentThread();
            check(afterHostOff == beforeHostOff,
                "Disabled projection parity host allocates 0 B across 200 pairs, got " + (afterHostOff - beforeHostOff));
        }

        // 10b. Enabled host: refuses outside active pair, supports both overloads + two world scales,
        //      retains snapshot across EndPair(), surfaces diagnostics + FormatLine, and 0 B across 1,000 pairs
        using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets))
        {
            SrpStereoProjectionParityResult noPairRes;
            check(!hostOn.TryCheckPairStereoProjectionParity(leftCam, rightCam, out noPairRes) &&
                  hostOn.ProjectionParityChecks == 0,
                "TryCheckPairStereoProjectionParity refuses check outside active pair");

            SrpStereoProjectionParityResult okRes;
            using (var pair = hostOn.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                check(pair.Active &&
                      hostOn.TryCheckPairStereoProjectionParity(leftCam, rightCam, 1.0f, out okRes) &&
                      okRes.IsOk &&
                      Math.Abs(okRes.BaselineMeters - 0.064f) < 1e-4f &&
                      hostOn.TryCheckPairStereoProjectionParity(cmLeftCam, cmRightCam, 100.0f, out okRes) &&
                      okRes.IsOk &&
                      Math.Abs(okRes.BaselineMeters - 0.064f) < 1e-4f,
                    "Enabled host validates same 64 mm IPD at both 1.0 and 100.0 worldUnitsPerMeter");
            }

            // Snapshot retained across normal EndPair() teardown
            SrpCoordinatorDiagnostics postPairDiag;
            check(hostOn.TryReadDiagnostics(out postPairDiag) &&
                  postPairDiag.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Ok &&
                  postPairDiag.LastProjectionParityFlags == SrpStereoProjectionParityFlags.None &&
                  postPairDiag.ProjectionParityChecks == 2 &&
                  postPairDiag.ProjectionParityFailures == 0,
                "LastProjectionParityStatus is retained across normal EndPair() teardown");

            string diagLine = SrpCoordinatorDiagnostics.FormatLine(postPairDiag);
            check(diagLine.IndexOf("projectionParityChecks=2", StringComparison.Ordinal) >= 0 &&
                  diagLine.IndexOf("projectionParityFailures=0", StringComparison.Ordinal) >= 0 &&
                  diagLine.IndexOf("lastProjectionParityStatus=Ok", StringComparison.Ordinal) >= 0,
                "FormatLine includes projectionParityChecks, projectionParityFailures, and lastProjectionParityStatus");

            // 1,000 steady-state stereo pairs: 0 B allocated
            long beforeHostSteady = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 2; f < 1002; ++f)
            {
                using (var pair = hostOn.BeginPair(f, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    if (!pair.Active || !hostOn.TryCheckPairStereoProjectionParity(leftCam, rightCam, 1.0f, out okRes) || !okRes.IsOk)
                        throw new InvalidOperationException("Expected steady-state host projection parity check to pass");
                }
            }
            long afterHostSteady = GC.GetAllocatedBytesForCurrentThread();
            check(afterHostSteady == beforeHostSteady && hostOn.ProjectionParityChecks == 1002,
                "Expected 0 B allocated across 1,000 host stereo pairs with projection parity guard, got " + (afterHostSteady - beforeHostSteady));

            // Mismatch records failure counter & flags
            SrpStereoProjectionParityResult failRes;
            using (var pair = hostOn.BeginPair(1002, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                check(!hostOn.TryCheckPairStereoProjectionParity(cmLeftCam, cmRightCam, 1.0f, out failRes) &&
                      failRes.Status == SrpStereoProjectionParityStatus.BaselineInvalid &&
                      (failRes.Flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0 &&
                      hostOn.ProjectionParityFailures == 1,
                    "Mismatched worldUnitsPerMeter increments host ProjectionParityFailures");
            }
            check(hostOn.LastProjectionParityStatus == SrpStereoProjectionParityStatus.BaselineInvalid &&
                  (hostOn.LastProjectionParityFlags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0,
                "Mismatch LastProjectionParityStatus/Flags retained after normal EndPair()");
        }

        // 10c. Reentrant Dispose() from camera transform getter must not publish stale result
        SrpCoordinatorRuntimeHost reentrantHost = null;
        bool disposedInGetter = false;
        var reentrantCam = CreateEyeCamera(asymLeftProj, leftView, 0.1f, 1000f, leftPos);
        var reentrantTr = new ReentrantPositionTransform
        {
            localPosition = leftPos,
            OnPositionRead = () =>
            {
                if (!disposedInGetter && reentrantHost != null)
                {
                    disposedInGetter = true;
                    reentrantHost.Dispose();
                }
            }
        };
        reentrantCam.transform = reentrantTr;
        reentrantHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets);
        var rePair = reentrantHost.BeginPair(1, reentrantCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
        SrpStereoProjectionParityResult reRes;
        bool reOk = reentrantHost.TryCheckPairStereoProjectionParity(reentrantCam, rightCam, 1.0f, out reRes);
        check(!reOk &&
              disposedInGetter &&
              !reentrantHost.Active &&
              reRes.Status == SrpStereoProjectionParityStatus.Disabled &&
              reentrantHost.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Disabled &&
              reentrantHost.LastProjectionParityFlags == SrpStereoProjectionParityFlags.None,
            "Reentrant Dispose() during camera transform getter returns false and never publishes stale parity result");

        // 10d. Dispose() clears previously published LastProjectionParityStatus/Flags
        var dispHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets);
        using (var dp = dispHost.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
        {
            SrpStereoProjectionParityResult dr;
            check(dispHost.TryCheckPairStereoProjectionParity(leftCam, rightCam, out dr) &&
                  dispHost.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Ok,
                "Dispose clearing fixture populated LastProjectionParityStatus=Ok");
        }
        dispHost.Dispose();
        check(dispHost.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Disabled &&
              dispHost.LastProjectionParityFlags == SrpStereoProjectionParityFlags.None,
            "Dispose() clears LastProjectionParityStatus and LastProjectionParityFlags");

        // 10e. TripFault() clears previously published LastProjectionParityStatus/Flags
        var faultHostCfg = new SrpCoordinatorConfig(true, false, false, true, enableProjectionParityGuard: true);
        using (var faultHost = SrpCoordinatorRuntimeHost.CreateForTargets(faultHostCfg, targets))
        {
            using (var fp = faultHost.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                SrpStereoProjectionParityResult fr;
                check(faultHost.TryCheckPairStereoProjectionParity(leftCam, rightCam, out fr) &&
                      faultHost.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Ok,
                    "TripFault clearing fixture populated LastProjectionParityStatus=Ok");
                var fe = faultHost.BeginEye(0, leftCam, 1, 80f, 4, 0xCAFEUL, true, false, new ThrowingShadowSinkForProjParity());
                fe.Dispose();
            }
            check(faultHost.Faulted &&
                  faultHost.LastProjectionParityStatus == SrpStereoProjectionParityStatus.Disabled &&
                  faultHost.LastProjectionParityFlags == SrpStereoProjectionParityFlags.None,
                "TripFault() clears LastProjectionParityStatus and LastProjectionParityFlags");
        }

        // 10f. Stale projection check whose camera getter ends pair A, starts replacement pair B,
        //      and then throws must return false without faulting or tearing down pair B.
        using (var swapHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets))
        {
            var pairA = swapHost.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
            SrpCoordinatorRuntimeHost.PairLease pairB = default(SrpCoordinatorRuntimeHost.PairLease);
            bool swappedAndThrew = false;
            var swapCam = CreateEyeCamera(asymLeftProj, leftView, 0.1f, 1000f, leftPos);
            swapCam.transform = new ReentrantPositionTransform
            {
                localPosition = leftPos,
                OnPositionRead = () =>
                {
                    if (!swappedAndThrew)
                    {
                        swappedAndThrew = true;
                        pairA.Dispose();
                        pairB = swapHost.BeginPair(2, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                        throw new InvalidOperationException("Simulated stale camera getter throw after pair replacement");
                    }
                }
            };

            SrpStereoProjectionParityResult staleRes;
            bool staleOk = swapHost.TryCheckPairStereoProjectionParity(swapCam, rightCam, 1.0f, out staleRes);
            SrpStereoProjectionParityResult pairBRes;
            bool pairBOk = swapHost.TryCheckPairStereoProjectionParity(leftCam, rightCam, 1.0f, out pairBRes);
            check(!staleOk &&
                  swappedAndThrew &&
                  staleRes.Status == SrpStereoProjectionParityStatus.Disabled &&
                  swapHost.Active &&
                  !swapHost.Faulted &&
                  pairB.Active &&
                  pairBOk &&
                  pairBRes.IsOk,
                "Stale projection check that replaces pair A with pair B and throws returns false without faulting pair B");
            pairB.Dispose();
        }
    }

    sealed class ReentrantPositionTransform : Transform
    {
        public Action OnPositionRead;
        public override Vector3 position
        {
            get
            {
                if (OnPositionRead != null) OnPositionRead();
                return base.position;
            }
            set { base.position = value; }
        }
    }

    sealed class ThrowingShadowSinkForProjParity : ISrpShadowCascadeSink
    {
        public void BeginUpdate() { }
        public void SetShadowDistance(float shadowDistance) { }
        public void SetCascadeCount(int cascadeCount) { }
        public void SetCascade(int index, StereoShadowCascade cascade) { }
        public void Restore() => throw new InvalidOperationException("Simulated shadow sink fault for projection-parity clear test");
    }
}
