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

        public Il2CppStereoPassOutcome RenderStereoPair(in Il2CppStereoPassRequest request)
        {
            var pass = new CameraPass(client, request.Camera);
            var status = pass.Capture(request);
            var restored = Il2CppStatus.Ok;
            if (status == Il2CppStatus.Ok)
            {
                var eyes = request;
                bool completed = false;
                try
                {
                    StereoPair.Execute(ref pass, ref eyes);
                    status = pass.Status;
                    completed = true;
                }
                finally { restored = pass.Restore(request, completed); }
                if (status == Il2CppStatus.Ok && restored == Il2CppStatus.Ok && !pass.Ready(ref eyes))
                    status = pass.Status;
            }
            if (status == Il2CppStatus.Ok) status = restored;
            return new Il2CppStereoPassOutcome(status, restored, pass.Camera, pass.Near, pass.Far,
                pass.Left, pass.Right, restored == Il2CppStatus.Ok);
        }

        // Caller-owned targets and managed fallbacks, including setters that
        // can throw after mutating Unity state. One snapshot spans both eyes.
        struct CameraPass : IStereoPair<Il2CppStereoPassRequest>
        {
            readonly Il2CppIcallClient client;
            internal Il2CppStatus Status;
            internal Il2CppEyeRenderOutcome Left, Right;
            internal IntPtr Camera;
            internal float Near, Far;
            IntPtr target;
            Il2CppMat4 view, projection;
            bool targetDirty, viewDirty, projectionDirty;

            internal CameraPass(Il2CppIcallClient client, IntPtr camera)
            {
                this = default;
                this.client = client;
                Camera = camera;
                Left = Right = new Il2CppEyeRenderOutcome(Il2CppStatus.NotBound, IntPtr.Zero, 0, 0, false, false);
            }

            internal Il2CppStatus Capture(in Il2CppStereoPassRequest request)
            {
                var left = request.LeftEye;
                var right = request.RightEye;
                if (left.TargetRenderTexture == IntPtr.Zero || right.TargetRenderTexture == IntPtr.Zero ||
                    left.TargetRenderTexture == right.TargetRenderTexture) return Il2CppStatus.InvalidArgument;
                var status = Il2CppStereoPreflight.Validate(request.ViewMatrixRestoreMode,
                    request.ProjectionMatrixRestoreMode, left.WorldToCameraMatrix, left.ProjectionMatrix,
                    right.WorldToCameraMatrix, right.ProjectionMatrix);
                if (status != Il2CppStatus.Ok) return status;

                if (Camera == IntPtr.Zero)
                {
                    status = client.TryGetMainCamera(out var camera);
                    if (status != Il2CppStatus.Ok) return status;
                    if (camera == IntPtr.Zero) return Il2CppStatus.DestroyedObject;
                    Camera = camera;
                }
                status = client.TryGetCameraClipPlanes(Camera, out var near, out var far);
                if (status != Il2CppStatus.Ok) return status;
                Near = near;
                Far = far;
                status = client.TryGetCameraTargetTexture(Camera, out target);
                if (status != Il2CppStatus.Ok) return status;
                if (request.ViewMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix)
                {
                    status = client.TryGetCameraWorldToCameraMatrix(Camera, out view);
                    if (status != Il2CppStatus.Ok) return status;
                    if (!Il2CppIcallClient.IsFinite(view)) return Il2CppStatus.InvalidValue;
                }
                if (request.ProjectionMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix)
                {
                    status = client.TryGetCameraProjectionMatrix(Camera, out projection);
                    if (status != Il2CppStatus.Ok) return status;
                    if (!Il2CppIcallClient.IsFinite(projection)) return Il2CppStatus.InvalidValue;
                }
                return Il2CppStatus.Ok;
            }

            public bool Ready(ref Il2CppStereoPassRequest request)
            {
                if (!Left.Rendered)
                {
                    Left = Prepare(request.LeftEye);
                    Status = Left.Status;
                    if (Status == Il2CppStatus.Ok)
                    {
                        Right = Prepare(request.RightEye);
                        Status = Right.Status;
                    }
                    if (Status == Il2CppStatus.Ok && Left.NativeTexturePtr == Right.NativeTexturePtr)
                        Status = Il2CppStatus.InvalidArgument;
                    // Creating the second target can also invalidate the first one.
                    if (Status == Il2CppStatus.Ok && Right.CreatedRenderTexture)
                        Status = CheckTarget(request.LeftEye.TargetRenderTexture, Left.NativeTexturePtr);
                }
                else
                {
                    Status = CheckTarget(request.LeftEye.TargetRenderTexture, Left.NativeTexturePtr);
                    if (Status == Il2CppStatus.Ok)
                        Status = CheckTarget(request.RightEye.TargetRenderTexture, Right.NativeTexturePtr);
                }
                return Status == Il2CppStatus.Ok;
            }

            Il2CppStatus CheckTarget(IntPtr texture, IntPtr expected)
            {
                var status = client.TryIsRenderTextureCreated(texture, out bool ready);
                if (status != Il2CppStatus.Ok) return status;
                if (!ready) return Il2CppStatus.DestroyedObject;
                status = client.TryGetNativeTexturePtr(texture, out var native);
                return status == Il2CppStatus.Ok && native != expected ? Il2CppStatus.DestroyedObject : status;
            }

            Il2CppEyeRenderOutcome Prepare(in Il2CppEyeRenderRequest eye)
            {
                var texture = eye.TargetRenderTexture;
                var status = client.TryIsRenderTextureCreated(texture, out bool ready);
                bool created = false;
                if (status == Il2CppStatus.Ok && !ready)
                {
                    if (eye.EnsureRenderTextureCreated) status = client.TryCreateRenderTexture(texture, out ready);
                    if (status == Il2CppStatus.Ok && !ready) status = Il2CppStatus.InvalidValue;
                    created = status == Il2CppStatus.Ok;
                }
                if (status != Il2CppStatus.Ok)
                    return new Il2CppEyeRenderOutcome(status, IntPtr.Zero, 0, 0, false, false);

                status = client.TryGetTextureSize(texture, out int width, out int height);
                if (status != Il2CppStatus.Ok)
                    return new Il2CppEyeRenderOutcome(status, IntPtr.Zero, 0, 0, false, created);
                IntPtr native = IntPtr.Zero;
                if (width <= 0 || height <= 0) status = Il2CppStatus.InvalidValue;
                else status = client.TryGetNativeTexturePtr(texture, out native);
                if (status == Il2CppStatus.Ok && native == IntPtr.Zero) status = Il2CppStatus.InvalidValue;
                return new Il2CppEyeRenderOutcome(status, native, width, height, false, created);
            }

            public bool Draw(ref Il2CppStereoPassRequest request, int index)
            {
                var eye = index == 0 ? request.LeftEye : request.RightEye;
                ref var result = ref (index == 0 ? ref Left : ref Right);
                targetDirty = true;
                var status = client.TrySetCameraTargetTexture(Camera, eye.TargetRenderTexture);
                if (status == Il2CppStatus.Ok)
                {
                    viewDirty = true;
                    status = client.TrySetCameraWorldToCameraMatrix(Camera, eye.WorldToCameraMatrix);
                }
                if (status == Il2CppStatus.Ok)
                {
                    projectionDirty = true;
                    status = client.TrySetCameraProjectionMatrix(Camera, eye.ProjectionMatrix);
                }
                if (status == Il2CppStatus.Ok) status = client.TryRenderCamera(Camera);
                Status = status;
                var rendered = status == Il2CppStatus.Ok;
                result = new Il2CppEyeRenderOutcome(status, rendered ? result.NativeTexturePtr : IntPtr.Zero,
                    result.Width, result.Height, rendered, result.CreatedRenderTexture);
                return rendered;
            }

            internal Il2CppStatus Restore(in Il2CppStereoPassRequest request, bool completed)
            {
                if (!targetDirty) return Il2CppStatus.Ok;
                Exception failure = null;
                Il2CppStatus status = Il2CppStatus.Ok;
                try { status = client.TrySetCameraTargetTexture(Camera, target); }
                catch (Exception ex) { failure = ex; }
                if (viewDirty)
                {
                    try
                    {
                        var st = request.ViewMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix
                            ? client.TrySetCameraWorldToCameraMatrix(Camera, view)
                            : client.TryResetCameraWorldToCameraMatrix(Camera);
                        if (status == Il2CppStatus.Ok) status = st;
                    }
                    catch (Exception ex) { failure ??= ex; }
                }
                if (projectionDirty)
                {
                    try
                    {
                        var st = request.ProjectionMatrixRestoreMode == Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix
                            ? client.TrySetCameraProjectionMatrix(Camera, projection)
                            : client.TryResetCameraProjectionMatrix(Camera);
                        if (status == Il2CppStatus.Ok) status = st;
                    }
                    catch (Exception ex) { failure ??= ex; }
                }
                // Do not mask an exception already unwinding from Draw.
                if (completed && failure != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                return status;
            }
        }
    }
}
