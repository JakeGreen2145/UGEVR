using System;
using System.IO;
using System.Threading;
using Host = Ugevr.OpenXRD3D11Host;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.OpenXRD3D11Scheduler;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    // The controlled player owns the route reservation and drives this on the Unity thread.
    internal sealed partial class OpenXRBuiltInOwner
    {
        readonly Thread thread = Thread.CurrentThread;
        readonly Func<bool> exclusive;
        readonly string loader;
        readonly EngineCallbacks.OpenXRReservation reservation;
        readonly Scheduler scheduler;
        readonly Scheduler.RecordEyes recordOwnerEyes;
        readonly CameraLifetime selection;
        readonly TrackingOrigin origin = new TrackingOrigin();
        readonly double scale;
        readonly bool retainTilt;
        OpenXRBuiltInEyes eyes;
        internal HiddenAreaMeshPass HiddenArea { get; set; }
        RenderTexture bootstrap, left, right;
        IntPtr leftPtr, rightPtr;
        bool active, requireFullCleanup;
        ulong calibratedGeneration;
        long pumpToken;
        OpenXRD3D11Handoff.Frame pumpScheduled;

        internal bool Stopping { get; private set; }
        internal bool Drained { get; private set; }
        internal bool Calibrated { get { return origin.Initialized; } }
        internal Scheduler.Pass? LastPass { get; private set; }
        internal long SubmittedSelection { get; private set; }
        internal Camera SubmittedCamera { get; private set; }
        internal ulong Submitted { get; private set; }
        internal OpenXRD3D11Handoff.Frame LastScheduled { get; private set; }
        internal ulong Skipped { get; private set; }
        internal string Failure { get; private set; }
        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        internal D3D11VrsCamera VrsCamera { get; set; }

        internal OpenXRBuiltInOwner(string trustedLoader, Func<bool> ownsExclusiveRoute,
            double unitsPerMeter, bool retainGameTilt)
            : this(trustedLoader, ownsExclusiveRoute, unitsPerMeter, retainGameTilt, null) {}

        OpenXRBuiltInOwner(string trustedLoader, Func<bool> ownsExclusiveRoute,
            double unitsPerMeter, bool retainGameTilt, EngineCallbacks.OpenXRReservation inherited)
        {
            if (!OpenXRStartup.ValidPath(trustedLoader))
                throw new ArgumentException("Supply a trusted absolute local openxr_loader.dll path.");
            if (!(unitsPerMeter > 0) || Double.IsInfinity(unitsPerMeter))
                throw new ArgumentOutOfRangeException("unitsPerMeter");
            exclusive = ownsExclusiveRoute;
            RequireRoute();
            scale = unitsPerMeter;
            retainTilt = retainGameTilt;
            loader = trustedLoader;
            reservation = inherited ?? new EngineCallbacks.OpenXRReservation();
            try
            {
                recordOwnerEyes = RecordOwnerEyes;
                selection = new CameraLifetime(new RenderActivity());
                Allocate(ref bootstrap, 1, 1);
                // The owner controls both non-sRGB ARGB32 views. The scheduler
                // freezes the active scene encoding before allowing sRGB fallback.
                scheduler = new Scheduler(trustedLoader, bootstrap, 28, allowSrgbFallback: true);
            }
            catch
            {
                if (selection != null) selection.Dispose();
                Retire(ref bootstrap);
                if (inherited == null) reservation.Release();
                throw;
            }
        }

        void RequireRoute()
        {
            if (exclusive == null || !exclusive() || !ViewmodelPass.BuiltIn ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new InvalidOperationException("Requires exclusive OpenXR ownership and Built-in D3D11.");
        }

        static IntPtr Allocate(ref RenderTexture target, int width, int height)
        {
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.hideFlags = HideFlags.HideAndDontSave;
            target.useMipMap = false;
            target.antiAliasing = 1;
            if (!target.Create() || !target.IsCreated() || target.width != width || target.height != height ||
                target.format != RenderTextureFormat.ARGB32 || target.sRGB || target.depth <= 0 ||
                target.dimension != TextureDimension.Tex2D || target.antiAliasing != 1 || target.useMipMap)
                throw new InvalidOperationException("Could not create a linear ARGB32 OpenXR target.");
            var pointer = target.GetNativeTexturePtr();
            if (pointer == IntPtr.Zero) throw new InvalidOperationException("Missing OpenXR texture pointer.");
            return pointer;
        }

        void CheckLease(Prediction p)
        {
            if (!OpenXRBuiltInEyes.Ready(left, p) || !OpenXRBuiltInEyes.Ready(right, p) ||
                left.sRGB || right.sRGB || left.format != RenderTextureFormat.ARGB32 ||
                right.format != RenderTextureFormat.ARGB32 || leftPtr == rightPtr ||
                left.GetNativeTexturePtr() != leftPtr || right.GetNativeTexturePtr() != rightPtr)
                throw new InvalidOperationException("OpenXR target lease changed. Drain before replacement.");
        }

        static void Retire(ref RenderTexture target)
        {
            if (target)
            {
                if (target.IsCreated()) target.Release();
                UnityEngine.Object.Destroy(target);
            }
            target = null;
        }

        void CheckThread()
        {
            if (Thread.CurrentThread != thread || active)
                throw new InvalidOperationException("Expected a non-nested Unity main-thread pass.");
        }

        internal bool Read(out Host.Status status, bool forPump = false)
        {
            CheckThread();
            return forPump ? scheduler.ReadForPump(out status) : scheduler.Read(out status);
        }

        internal void OnCameraRelease(Action restore)
        {
            selection.Releasing += restore;
        }

        internal Scheduler.Pass Pump(Camera candidate)
        {
            CheckThread();
            if (Stopping) throw new InvalidOperationException("OpenXR is stopping.");
            active = true;
            try
            {
                RequireRoute();
                Host.Status status;
                if (scheduler.Read(out status) && status.State == Host.Phase.Failed)
                    throw new Scheduler.HostFailed(status);
                pumpToken = selection.Select(CameraLifetime.DesktopCandidate(candidate) ? candidate : null);
                pumpScheduled = new OpenXRD3D11Handoff.Frame();
                var pass = scheduler.Pump(recordOwnerEyes);
                LastPass = pass;
                if (pass == Scheduler.Pass.Submitted)
                {
                    SubmittedSelection = pumpToken;
                    SubmittedCamera = candidate;
                    LastScheduled = pumpScheduled;
                    ++Submitted;
                }
                if (pass == Scheduler.Pass.Skipped) ++Skipped;
                if (pass == Scheduler.Pass.Refused)
                    throw new InvalidOperationException("OpenXR completion refused.");
                return pass;
            }
            catch (Scheduler.HostFailed) { throw; } // Injector may replace before recording began.
            catch (Exception ex)
            {
                Stopping = true;
                Failure = ex.Message;
                throw;
            }
            finally { pumpToken = 0; active = false; }
        }

        bool RecordOwnerEyes(CommandBuffer unused, Prediction p, out RenderTexture l, out RenderTexture r)
        {
            l = r = null;
            if (eyes != null) CheckLease(p);
            if (p.Width == 0 || p.Height == 0 || p.Width > SystemInfo.maxTextureSize ||
                p.Height > SystemInfo.maxTextureSize) return false;
            OpenXRStereo pair;
            try { pair = new OpenXRStereo(p); }
            catch (ArgumentException) { return false; }
            if (!origin.Initialized || calibratedGeneration != p.Id.Generation)
            {
                origin.Recenter("true", pair.Head);
                calibratedGeneration = p.Id.Generation;
            }
            if (!selection.Valid(pumpToken)) return false;
            if (eyes == null)
            {
                leftPtr = Allocate(ref left, (int)p.Width, (int)p.Height);
                rightPtr = Allocate(ref right, (int)p.Width, (int)p.Height);
                CheckLease(p);
                eyes = new OpenXRBuiltInEyes(scheduler, selection, origin, scale, retainTilt, left, right)
                {
                    HiddenArea = HiddenArea,
                    CoordinatorHost = CoordinatorHost
                };
            }
            else if (eyes.CoordinatorHost != CoordinatorHost)
            {
                eyes.CoordinatorHost = CoordinatorHost;
            }
            eyes.VrsCamera = VrsCamera;
            bool rendered = eyes.Render(pumpToken, p, pair);
            RequireRoute();
            CheckLease(p);
            if (!rendered) return false;
            pumpScheduled = p.Id;
            CapturePose(pair);
            CaptureActions(p.Id);
            l = left;
            r = right;
            return true;
        }

        // Erased in standalone and hosted copies without the Mono injector.
        partial void CapturePose(OpenXRStereo pair);
        partial void CheckActionCleanup(Host.Status final);
        partial void CaptureActions(OpenXRD3D11Handoff.Frame frame);

        internal bool TryDrain()
        {
            return Drain(false);
        }

        // Only the successor may release the reservation after a successful handoff.
        internal OpenXRBuiltInOwner Replace(Action flush, Action<Host.Status> verify)
        {
            CheckThread();
            if (Stopping) throw new InvalidOperationException("OpenXR is stopping.");
            RequireRoute();
            // A terminal cleanup retry must not relax the replacement checks.
            requireFullCleanup = true;
            if (!Drain(true))
            {
                active = true;
                try { flush(); }
                finally { active = false; }
                if (!Drain(true)) throw new InvalidOperationException("Render drain not acknowledged.");
            }
            try
            {
                Host.Status final;
                if (!Read(out final)) throw new InvalidOperationException("Missing final host status.");
                verify(final);
                return new OpenXRBuiltInOwner(loader, exclusive, scale, retainTilt, reservation)
                {
                    HiddenArea = HiddenArea,
                    CoordinatorHost = CoordinatorHost
                };
            }
            catch
            {
                reservation.Release();
                throw;
            }
        }

        bool Drain(bool replacing)
        {
            CheckThread();
            if (Drained) return true;
            Stopping = active = true;
            try
            {
                if (HiddenArea != null) HiddenArea.Dispose();
                bool released = eyes == null ? scheduler.TryDrain() : eyes.TryDrain();
                if (!released) return false;
                selection.Dispose();
                Retire(ref right);
                Retire(ref left);
                Retire(ref bootstrap);
                Host.Status final;
                // INT_MIN means the native owner never acquired an instance.
                // A failed destroy retains the loader and poisons this domain.
                if (!scheduler.Read(out final))
                    throw new InvalidOperationException("Missing final host status. Restart the player.");
                CheckActionCleanup(final);
                if (requireFullCleanup && (final.State != Host.Phase.Drained || final.DestroyColor != 0 ||
                    final.DestroySpace != 0 || final.DestroySession != 0 || final.DestroyInstance != 0))
                    throw new InvalidOperationException("OpenXR replacement cleanup unconfirmed. Restart the player. " +
                        final + " color=" + final.DestroyColor + " space=" + final.DestroySpace +
                        " session=" + final.DestroySession + " instance=" + final.DestroyInstance);
                if (final.DestroyInstance != 0 && final.DestroyInstance != int.MinValue)
                    throw new InvalidOperationException("OpenXR instance destruction unconfirmed. Restart the player. Result=" + final.DestroyInstance);
                if (!replacing) reservation.Release();
                Drained = true;
                return true;
            }
            finally { active = false; }
        }
    }

    // One main-thread producer per scheduler. The owner leases the pair through drain.
    internal sealed class OpenXRBuiltInEyes
    {
        internal HiddenAreaMeshPass HiddenArea { get; set; }
        readonly Scheduler scheduler;
        readonly Scheduler.RecordEyes recordEyes;
        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        internal D3D11VrsCamera VrsCamera { get; set; }

        readonly Camera.CameraCallback onPreRenderCheck;
        readonly CameraLifetime selection;
        readonly TrackingOrigin origin;
        readonly double scale;
        readonly bool retainTilt;
        readonly RenderTexture left, right;
        Camera eye;
        Transform eyeTransform;
        GameObject owner;
        long activeSelectionToken;
        RenderTexture drawTarget;
        Matrix4x4 drawWorldToCamera, drawCulling, drawProjection;
        int drawMask, drawObserved;
        CameraClearFlags drawClear;
        Rect drawRect;

        internal OpenXRBuiltInEyes(Scheduler scheduler, CameraLifetime selection, TrackingOrigin origin,
            double unitsPerMeter, bool retainGameTilt, RenderTexture left, RenderTexture right)
        {
            if (scheduler == null || selection == null || origin == null)
                throw new ArgumentNullException();
            this.scheduler = scheduler;
            this.recordEyes = RecordEyes;
            this.onPreRenderCheck = OnPreRenderCheck;
            this.selection = selection;
            this.origin = origin;
            scale = unitsPerMeter;
            retainTilt = retainGameTilt;
            this.left = left;
            this.right = right;
        }

        internal Scheduler.Pass Pump(long selectionToken)
        {
            activeSelectionToken = selectionToken;
            try { return scheduler.Pump(recordEyes); }
            finally { activeSelectionToken = 0; }
        }

        bool RecordEyes(CommandBuffer unused, Prediction prediction, out RenderTexture l, out RenderTexture r)
        {
            l = r = null;
            OpenXRStereo pair;
            try { pair = new OpenXRStereo(prediction); }
            catch (ArgumentException) { return false; }
            if (!Render(activeSelectionToken, prediction, pair)) return false;
            l = left;
            r = right;
            return true;
        }

        internal bool TryDrain()
        {
            if (!scheduler.TryDrain()) return false;
            if (owner) UnityEngine.Object.Destroy(owner);
            owner = null;
            eye = null;
            eyeTransform = null;
            return true;
        }

        internal static bool Ready(RenderTexture target, Prediction p)
        {
            return target && target.IsCreated() && target.width == p.Width && target.height == p.Height &&
                target.dimension == TextureDimension.Tex2D && target.antiAliasing == 1 && !target.useMipMap &&
                target.depth > 0 && (target.format == RenderTextureFormat.ARGB32 || target.format == RenderTextureFormat.BGRA32);
        }

        bool Valid(long token, Camera source, Prediction p)
        {
            return selection.Valid(token) && ReferenceEquals(source, selection.Current) &&
                CameraLifetime.DesktopCandidate(source) && ViewmodelPass.BuiltIn &&
                (source.clearFlags == CameraClearFlags.Skybox || source.clearFlags == CameraClearFlags.SolidColor) &&
                Ready(left, p) && Ready(right, p) && left != right &&
                left.format == right.format && left.sRGB == right.sRGB;
        }

        struct View
        {
            internal readonly Vector3 Position;
            internal readonly Quaternion Rotation;
            internal readonly Matrix4x4 Projection;

            internal View(RigidPose pose, EyeFrustum bounds)
            {
                var p = pose.Position;
                var q = pose.Rotation;
                Position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                Rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                if (!Finite(Position.x) || !Finite(Position.y) || !Finite(Position.z) ||
                    (float)bounds.Left >= (float)bounds.Right || (float)bounds.Bottom >= (float)bounds.Top)
                    throw new ArgumentException("Unrepresentable Unity eye view.");
                Projection = Matrix4x4.Frustum((float)bounds.Left, (float)bounds.Right,
                    (float)bounds.Bottom, (float)bounds.Top, (float)bounds.Near, (float)bounds.Far);
                if (!Finite(Projection.m00) || !Finite(Projection.m01) || !Finite(Projection.m02) || !Finite(Projection.m03) ||
                    !Finite(Projection.m10) || !Finite(Projection.m11) || !Finite(Projection.m12) || !Finite(Projection.m13) ||
                    !Finite(Projection.m20) || !Finite(Projection.m21) || !Finite(Projection.m22) || !Finite(Projection.m23) ||
                    !Finite(Projection.m30) || !Finite(Projection.m31) || !Finite(Projection.m32) || !Finite(Projection.m33))
                    throw new ArgumentException("Nonfinite Unity projection.");
            }

            static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        }

        internal bool Render(long token, Prediction p, OpenXRStereo pair)
        {
            var source = selection.Current;
            if (!Valid(token, source, p) || !origin.Initialized || origin.Offset == null) return false;
            var leftPtr = left.GetNativeTexturePtr();
            var rightPtr = right.GetNativeTexturePtr();
            if (leftPtr == IntPtr.Zero || rightPtr == IntPtr.Zero || leftPtr == rightPtr) return false;
            var sourceTransform = source.transform;
            var position = sourceTransform.position;
            var rotation = sourceTransform.rotation;
            float near = source.nearClipPlane, far = source.farClipPlane;
            int mask = source.cullingMask;
            var projection = source.projectionMatrix;
            var worldToCamera = source.worldToCameraMatrix;
            var clear = source.clearFlags;
            // Resolve both views before any camera callback can change the calibration.
            RigidPose leftPose, rightPose;
            EyeFrustum leftFrustum, rightFrustum;
            View l, r;
            try
            {
                var anchor = new RigidPose(new Position(position.x, position.y, position.z),
                    new Orientation(rotation.x, rotation.y, rotation.z, rotation.w));
                leftPose = pair.ComposeEye(0, anchor, origin, scale, retainTilt);
                rightPose = pair.ComposeEye(1, anchor, origin, scale, retainTilt);
                leftFrustum = pair.Left.Frustum(near, far);
                rightFrustum = pair.Right.Frustum(near, far);
                l = new View(leftPose, leftFrustum);
                r = new View(rightPose, rightFrustum);
            }
            catch (ArgumentException) { return false; }

            if (!eye)
            {
                if (owner) UnityEngine.Object.Destroy(owner);
                owner = new GameObject("UGEVR OpenXR eye");
                owner.hideFlags = HideFlags.HideAndDontSave;
                eye = owner.AddComponent<Camera>();
                eyeTransform = eye.transform;
                eye.enabled = false;
            }

            var active = RenderTexture.active;
            try
            {
                eye.CopyFrom(source);
                eye.enabled = false;
                eye.stereoTargetEye = StereoTargetEyeMask.None;
                eye.rect = new Rect(0, 0, 1, 1);
#if UGEVR_OPENXR_DEPTH
                scheduler.BindDepth(p.Id, left, right, near, far, scale);
#endif
                var host = CoordinatorHost;
                var srpPair = (host != null && host.Active)
                    ? host.BeginPair(
                        Time.frameCount, source,
                        leftPose, leftFrustum, rightPose, rightFrustum,
                        QualitySettings.shadowDistance, QualitySettings.shadowCascades, false)
                    : default(SrpCoordinatorRuntimeHost.PairLease);
                using (srpPair)
                {
                for (int i = 0; i < 2; ++i)
                {
                    bool drawn = i == 0
                        ? Draw(0, ref l, left, srpPair.Active)
                        : Draw(1, ref r, right, srpPair.Active);
                    if (!drawn ||
                        !Valid(token, source, p) || !UnityValue.Same(sourceTransform.position, position) ||
                        !UnityValue.Same(sourceTransform.rotation, rotation) || source.nearClipPlane != near ||
                        source.farClipPlane != far || source.cullingMask != mask || source.clearFlags != clear ||
                        !UnityValue.Same(source.projectionMatrix, projection) ||
                        !UnityValue.Same(source.worldToCameraMatrix, worldToCamera)) return false;
                    // A callback may have recreated either texture. Never draw the right
                    // eye into a replacement or submit a pair from different resources.
                    if (left.GetNativeTexturePtr() != leftPtr || right.GetNativeTexturePtr() != rightPtr)
                        return false;
#if UGEVR_OPENXR_DEPTH
                    scheduler.CheckDepth(left, right);
#endif
                }
                }
                return true;
            }
            finally
            {
                try
                {
                    if (eye)
                    {
                        eye.enabled = false;
                        eye.targetTexture = null;
                    }
                }
                finally { RenderTexture.active = active; }
            }
        }

        bool DrawUnchanged()
        {
            return eye && eye.targetTexture == drawTarget && !eye.enabled &&
#if UGEVR_OPENXR_DEPTH
                scheduler.DepthClipsMatch(eye) &&
#endif
                eye.stereoTargetEye == StereoTargetEyeMask.None && !eye.orthographic &&
                eye.cullingMask == drawMask && eye.clearFlags == drawClear && UnityValue.Same(eye.rect, drawRect) &&
                UnityValue.Same(eye.worldToCameraMatrix, drawWorldToCamera) && UnityValue.Same(eye.cullingMatrix, drawCulling) &&
                UnityValue.Same(eye.projectionMatrix, drawProjection);
        }

        void OnPreRenderCheck(Camera camera)
        {
            if (camera == eye) drawObserved = drawObserved == 0 && DrawUnchanged() ? 1 : -1;
        }

        bool Draw(int eyeIndex, ref View view, RenderTexture target, bool srpPairActive)
        {
            eye.targetTexture = target;
            eyeTransform.position = view.Position;
            eyeTransform.rotation = view.Rotation;
            eye.ResetWorldToCameraMatrix();
            eye.projectionMatrix = view.Projection;
            eye.ResetCullingMatrix();
            drawTarget = target;
            drawWorldToCamera = eye.worldToCameraMatrix;
            drawCulling = eye.cullingMatrix;
            drawProjection = view.Projection;
            drawMask = eye.cullingMask;
            drawClear = eye.clearFlags;
            drawRect = eye.rect;
            drawObserved = 0;
            try
            {
#if UGEVR_OPENXR_DEPTH
                if (!scheduler.DepthClipsMatch(eye)) return false;
#endif
                var host = CoordinatorHost;
                using (var srpEye = (srpPairActive && host != null && host.Active)
                    ? host.BeginEye(eyeIndex, eye, Time.frameCount, QualitySettings.shadowDistance, QualitySettings.shadowCascades, 0UL, QualitySettings.shadows != ShadowQuality.Disable, false)
                    : default(SrpCoordinatorRuntimeHost.EyeLease))
                {
                    Camera.onPreRender += onPreRenderCheck;
                    try
                    {
                        using (HiddenArea == null ? default(HiddenAreaMeshPass.Scope) : HiddenArea.Begin(eye, target, eyeIndex))
                        using (VrsCamera == null ? default(D3D11VrsCamera.Lease) : VrsCamera.Begin(eye, eyeIndex, drawProjection))
                            eye.Render();
                    }
                    finally { Camera.onPreRender -= onPreRenderCheck; }
                    if (srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
                }
                return drawObserved == 1 && DrawUnchanged();
            }
            finally { drawTarget = null; }
        }
    }
}
