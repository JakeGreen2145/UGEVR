using System;

namespace Ugevr.Il2Cpp
{
    public readonly struct Il2CppEyeRenderRequest
    {
        public IntPtr TargetRenderTexture { get; }
        public Il2CppMat4 WorldToCameraMatrix { get; }
        public Il2CppMat4 ProjectionMatrix { get; }
        public bool EnsureRenderTextureCreated { get; }

        public Il2CppEyeRenderRequest(
            IntPtr targetRenderTexture,
            in Il2CppMat4 worldToCameraMatrix,
            in Il2CppMat4 projectionMatrix,
            bool ensureRenderTextureCreated = true)
        {
            TargetRenderTexture = targetRenderTexture;
            WorldToCameraMatrix = worldToCameraMatrix;
            ProjectionMatrix = projectionMatrix;
            EnsureRenderTextureCreated = ensureRenderTextureCreated;
        }
    }

    public enum Il2CppCameraMatrixRestoreMode
    {
        Unspecified = 0,
        ResetToAutomatic = 1,
        RestoreCapturedMatrix = 2
    }

    public readonly struct Il2CppStereoPassRequest
    {
        public IntPtr Camera { get; }
        public Il2CppEyeRenderRequest LeftEye { get; }
        public Il2CppEyeRenderRequest RightEye { get; }
        public Il2CppCameraMatrixRestoreMode ViewMatrixRestoreMode { get; }
        public Il2CppCameraMatrixRestoreMode ProjectionMatrixRestoreMode { get; }

        public Il2CppStereoPassRequest(
            IntPtr camera,
            in Il2CppEyeRenderRequest leftEye,
            in Il2CppEyeRenderRequest rightEye,
            Il2CppCameraMatrixRestoreMode viewMatrixRestoreMode,
            Il2CppCameraMatrixRestoreMode projectionMatrixRestoreMode)
        {
            Camera = camera;
            LeftEye = leftEye;
            RightEye = rightEye;
            ViewMatrixRestoreMode = viewMatrixRestoreMode;
            ProjectionMatrixRestoreMode = projectionMatrixRestoreMode;
        }
    }

    public readonly struct Il2CppEyeRenderOutcome
    {
        public Il2CppStatus Status { get; }
        public IntPtr NativeTexturePtr { get; }
        public int Width { get; }
        public int Height { get; }
        public bool Rendered { get; }
        public bool CreatedRenderTexture { get; }

        public Il2CppEyeRenderOutcome(
            Il2CppStatus status,
            IntPtr nativeTexturePtr,
            int width,
            int height,
            bool rendered,
            bool createdRenderTexture)
        {
            Status = status;
            NativeTexturePtr = nativeTexturePtr;
            Width = width;
            Height = height;
            Rendered = rendered;
            CreatedRenderTexture = createdRenderTexture;
        }
    }

    public readonly struct Il2CppStereoPassOutcome
    {
        public Il2CppStatus Status { get; }
        public Il2CppStatus RestoreStatus { get; }
        public IntPtr Camera { get; }
        public float NearClip { get; }
        public float FarClip { get; }
        public Il2CppEyeRenderOutcome LeftEye { get; }
        public Il2CppEyeRenderOutcome RightEye { get; }
        public bool RestoredCleanly { get; }
        public bool BothEyesRendered => LeftEye.Rendered && RightEye.Rendered;

        public Il2CppStereoPassOutcome(
            Il2CppStatus status,
            Il2CppStatus restoreStatus,
            IntPtr camera,
            float nearClip,
            float farClip,
            in Il2CppEyeRenderOutcome leftEye,
            in Il2CppEyeRenderOutcome rightEye,
            bool restoredCleanly)
        {
            Status = status;
            RestoreStatus = restoreStatus;
            Camera = camera;
            NearClip = nearClip;
            FarClip = farClip;
            LeftEye = leftEye;
            RightEye = rightEye;
            RestoredCleanly = restoredCleanly;
        }
    }

    // Transactional stereo eye rendering driver built directly on Il2CppIcallClient.
    // Avoids managed Camera/Transform/RenderTexture wrappers in stripped IL2CPP builds and
    // guarantees Unity explicit matrix flags (worldToCameraMatrix / projectionMatrix) and
    // original targetTexture are restored even on partial eye failures or fallback exceptions.
    public sealed class Il2CppStereoEyeDriver
    {
        readonly Il2CppIcallClient client;

        public Il2CppStereoEyeDriver(Il2CppIcallClient client)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
        }

        static bool IsValidRestoreMode(Il2CppCameraMatrixRestoreMode mode) =>
            mode == Il2CppCameraMatrixRestoreMode.ResetToAutomatic ||
            mode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix;

        public Il2CppStereoPassOutcome RenderStereoPair(in Il2CppStereoPassRequest request)
        {
            var emptyEye = new Il2CppEyeRenderOutcome(Il2CppStatus.NotBound, IntPtr.Zero, 0, 0, false, false);

            // Fail closed before any camera mutation if caller did not explicitly specify both matrix restore modes.
            if (!IsValidRestoreMode(request.ViewMatrixRestoreMode) ||
                !IsValidRestoreMode(request.ProjectionMatrixRestoreMode))
            {
                return new Il2CppStereoPassOutcome(
                    Il2CppStatus.InvalidArgument, Il2CppStatus.Ok, request.Camera, 0f, 0f, emptyEye, emptyEye, true);
            }

            // Validate both eye requests up front before mutating any Unity camera state.
            if (request.LeftEye.TargetRenderTexture == IntPtr.Zero ||
                request.RightEye.TargetRenderTexture == IntPtr.Zero)
            {
                return new Il2CppStereoPassOutcome(
                    Il2CppStatus.InvalidArgument, Il2CppStatus.Ok, request.Camera, 0f, 0f, emptyEye, emptyEye, true);
            }

            if (!Il2CppIcallClient.IsFinite(request.LeftEye.WorldToCameraMatrix) ||
                !Il2CppIcallClient.IsFinite(request.LeftEye.ProjectionMatrix) ||
                !Il2CppIcallClient.IsFinite(request.RightEye.WorldToCameraMatrix) ||
                !Il2CppIcallClient.IsFinite(request.RightEye.ProjectionMatrix))
            {
                return new Il2CppStereoPassOutcome(
                    Il2CppStatus.InvalidValue, Il2CppStatus.Ok, request.Camera, 0f, 0f, emptyEye, emptyEye, true);
            }

            IntPtr camera = request.Camera;
            if (camera == IntPtr.Zero)
            {
                var mainStatus = client.TryGetMainCamera(out camera);
                if (mainStatus != Il2CppStatus.Ok)
                {
                    return new Il2CppStereoPassOutcome(
                        mainStatus, Il2CppStatus.Ok, IntPtr.Zero, 0f, 0f, emptyEye, emptyEye, true);
                }
                if (camera == IntPtr.Zero)
                {
                    return new Il2CppStereoPassOutcome(
                        Il2CppStatus.DestroyedObject, Il2CppStatus.Ok, IntPtr.Zero, 0f, 0f, emptyEye, emptyEye, true);
                }
            }

            var clipStatus = client.TryGetCameraClipPlanes(camera, out float nearClip, out float farClip);
            if (clipStatus != Il2CppStatus.Ok)
            {
                return new Il2CppStereoPassOutcome(
                    clipStatus, Il2CppStatus.Ok, camera, 0f, 0f, emptyEye, emptyEye, true);
            }

            var origTargetStatus = client.TryGetCameraTargetTexture(camera, out IntPtr originalTargetTexture);
            if (origTargetStatus != Il2CppStatus.Ok)
            {
                return new Il2CppStereoPassOutcome(
                    origTargetStatus, Il2CppStatus.Ok, camera, nearClip, farClip, emptyEye, emptyEye, true);
            }

            Il2CppMat4 originalView = default;
            if (request.ViewMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix)
            {
                var origViewStatus = client.TryGetCameraWorldToCameraMatrix(camera, out originalView);
                if (origViewStatus != Il2CppStatus.Ok)
                {
                    return new Il2CppStereoPassOutcome(
                        origViewStatus, Il2CppStatus.Ok, camera, nearClip, farClip, emptyEye, emptyEye, true);
                }
                if (!Il2CppIcallClient.IsFinite(originalView))
                {
                    return new Il2CppStereoPassOutcome(
                        Il2CppStatus.InvalidValue, Il2CppStatus.Ok, camera, nearClip, farClip, emptyEye, emptyEye, true);
                }
            }

            Il2CppMat4 originalProj = default;
            if (request.ProjectionMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix)
            {
                var origProjStatus = client.TryGetCameraProjectionMatrix(camera, out originalProj);
                if (origProjStatus != Il2CppStatus.Ok)
                {
                    return new Il2CppStereoPassOutcome(
                        origProjStatus, Il2CppStatus.Ok, camera, nearClip, farClip, emptyEye, emptyEye, true);
                }
                if (!Il2CppIcallClient.IsFinite(originalProj))
                {
                    return new Il2CppStereoPassOutcome(
                        Il2CppStatus.InvalidValue, Il2CppStatus.Ok, camera, nearClip, farClip, emptyEye, emptyEye, true);
                }
            }

            bool targetDirty = false;
            bool viewDirty = false;
            bool projDirty = false;
            bool bodyCompleted = false;
            Il2CppEyeRenderOutcome leftOutcome = emptyEye;
            Il2CppEyeRenderOutcome rightOutcome = emptyEye;
            Il2CppStatus overallStatus = Il2CppStatus.Ok;
            Il2CppStatus restoreStatus = Il2CppStatus.Ok;

            try
            {
                leftOutcome = RenderSingleEye(camera, request.LeftEye, ref targetDirty, ref viewDirty, ref projDirty);
                if (leftOutcome.Status != Il2CppStatus.Ok)
                {
                    overallStatus = leftOutcome.Status;
                }
                else
                {
                    rightOutcome = RenderSingleEye(camera, request.RightEye, ref targetDirty, ref viewDirty, ref projDirty);
                    if (rightOutcome.Status != Il2CppStatus.Ok)
                    {
                        overallStatus = rightOutcome.Status;
                    }
                }
                bodyCompleted = true;
            }
            finally
            {
                Exception restoreException = null;
                if (targetDirty)
                {
                    try
                    {
                        var st = client.TrySetCameraTargetTexture(camera, originalTargetTexture);
                        if (st != Il2CppStatus.Ok && restoreStatus == Il2CppStatus.Ok) restoreStatus = st;
                    }
                    catch (Exception ex) { if (restoreException == null) restoreException = ex; }
                }
                if (viewDirty)
                {
                    try
                    {
                        var st = request.ViewMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix
                            ? client.TrySetCameraWorldToCameraMatrix(camera, in originalView)
                            : client.TryResetCameraWorldToCameraMatrix(camera);
                        if (st != Il2CppStatus.Ok && restoreStatus == Il2CppStatus.Ok) restoreStatus = st;
                    }
                    catch (Exception ex) { if (restoreException == null) restoreException = ex; }
                }
                if (projDirty)
                {
                    try
                    {
                        var st = request.ProjectionMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix
                            ? client.TrySetCameraProjectionMatrix(camera, in originalProj)
                            : client.TryResetCameraProjectionMatrix(camera);
                        if (st != Il2CppStatus.Ok && restoreStatus == Il2CppStatus.Ok) restoreStatus = st;
                    }
                    catch (Exception ex) { if (restoreException == null) restoreException = ex; }
                }
                if (restoreException != null && bodyCompleted)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(restoreException).Throw();
                }
            }

            bool restoredCleanly = restoreStatus == Il2CppStatus.Ok;
            if (overallStatus == Il2CppStatus.Ok && !restoredCleanly)
            {
                overallStatus = restoreStatus;
            }

            return new Il2CppStereoPassOutcome(
                overallStatus,
                restoreStatus,
                camera,
                nearClip,
                farClip,
                leftOutcome,
                rightOutcome,
                restoredCleanly);
        }

        Il2CppEyeRenderOutcome RenderSingleEye(
            IntPtr camera,
            in Il2CppEyeRenderRequest eye,
            ref bool targetDirty,
            ref bool viewDirty,
            ref bool projDirty)
        {
            bool createdNow = false;
            var isCreatedStatus = client.TryIsRenderTextureCreated(eye.TargetRenderTexture, out bool isCreated);
            if (isCreatedStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(isCreatedStatus, IntPtr.Zero, 0, 0, false, false);
            }

            if (!isCreated)
            {
                if (!eye.EnsureRenderTextureCreated)
                {
                    return new Il2CppEyeRenderOutcome(Il2CppStatus.InvalidValue, IntPtr.Zero, 0, 0, false, false);
                }
                var createStatus = client.TryCreateRenderTexture(eye.TargetRenderTexture, out bool created);
                if (createStatus != Il2CppStatus.Ok)
                {
                    return new Il2CppEyeRenderOutcome(createStatus, IntPtr.Zero, 0, 0, false, false);
                }
                if (!created)
                {
                    return new Il2CppEyeRenderOutcome(Il2CppStatus.InvalidValue, IntPtr.Zero, 0, 0, false, false);
                }
                createdNow = true;
            }

            var sizeStatus = client.TryGetTextureSize(eye.TargetRenderTexture, out int width, out int height);
            if (sizeStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(sizeStatus, IntPtr.Zero, 0, 0, false, createdNow);
            }
            if (width <= 0 || height <= 0)
            {
                return new Il2CppEyeRenderOutcome(Il2CppStatus.InvalidValue, IntPtr.Zero, width, height, false, createdNow);
            }

            targetDirty = true;
            var targetStatus = client.TrySetCameraTargetTexture(camera, eye.TargetRenderTexture);
            if (targetStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(targetStatus, IntPtr.Zero, width, height, false, createdNow);
            }

            viewDirty = true;
            var viewStatus = client.TrySetCameraWorldToCameraMatrix(camera, eye.WorldToCameraMatrix);
            if (viewStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(viewStatus, IntPtr.Zero, width, height, false, createdNow);
            }

            projDirty = true;
            var projStatus = client.TrySetCameraProjectionMatrix(camera, eye.ProjectionMatrix);
            if (projStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(projStatus, IntPtr.Zero, width, height, false, createdNow);
            }

            var renderStatus = client.TryRenderCamera(camera);
            if (renderStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(renderStatus, IntPtr.Zero, width, height, false, createdNow);
            }

            var nativePtrStatus = client.TryGetNativeTexturePtr(eye.TargetRenderTexture, out IntPtr nativePtr);
            if (nativePtrStatus != Il2CppStatus.Ok)
            {
                return new Il2CppEyeRenderOutcome(nativePtrStatus, IntPtr.Zero, width, height, true, createdNow);
            }
            if (nativePtr == IntPtr.Zero)
            {
                return new Il2CppEyeRenderOutcome(Il2CppStatus.InvalidValue, IntPtr.Zero, width, height, true, createdNow);
            }

            return new Il2CppEyeRenderOutcome(Il2CppStatus.Ok, nativePtr, width, height, true, createdNow);
        }
    }
}
