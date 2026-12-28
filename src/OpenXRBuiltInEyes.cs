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
    // Optional adapter. Standalone hosts only need the Built-in camera surface.
    internal interface IOpenXRSrpEyes : IDisposable
    {
        bool Current { get; }
        void BeginPair(RenderTexture left, RenderTexture right);
        void Draw(Camera source, Camera view, int index, HiddenAreaMeshPass mask,
            D3D11VrsCamera vrs, StereoFrameExecutor frame);
    }

    // The controlled player owns the route reservation and drives this on the Unity thread.
    internal sealed partial class OpenXRBuiltInOwner
    {
        readonly Thread thread = Thread.CurrentThread;
        readonly Func<bool> exclusive;
        readonly string loader;
        readonly DepthSettings? depth;
        readonly EngineCallbacks.OpenXRReservation reservation;
        readonly Scheduler scheduler;
        readonly Scheduler.RecordEyes recordOwnerEyes;
        readonly CameraLifetime selection;
        readonly TrackingOrigin origin = new TrackingOrigin();
        double scale;
        bool retainTilt;
        readonly IOpenXRSrpEyes srp;
        readonly bool requestWarp;
        internal float NearLimitMeters { get; set; }
        internal float FarLimitMeters { get; set; }
        internal uint EyeWidth { get; private set; }
        internal uint EyeHeight { get; private set; }
        internal bool ResizePending { get; private set; }
        OpenXRBuiltInEyes eyes;
        internal HiddenAreaMeshPass HiddenArea { get; set; }
        internal Func<int, int, EyeTargetSet> SelectTargets { get; set; }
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
            double unitsPerMeter, bool retainGameTilt, IOpenXRSrpEyes pipeline = null, DepthSettings? depth = null,
            bool spaceWarp = false)
            : this(trustedLoader, ownsExclusiveRoute, unitsPerMeter, retainGameTilt, pipeline, depth, null, spaceWarp) {}

        OpenXRBuiltInOwner(string trustedLoader, Func<bool> ownsExclusiveRoute,
            double unitsPerMeter, bool retainGameTilt, IOpenXRSrpEyes pipeline, DepthSettings? depth,
            EngineCallbacks.OpenXRReservation inherited, bool spaceWarp)
        {
            if (!OpenXRStartup.ValidPath(trustedLoader))
                throw new ArgumentException("Supply a trusted absolute local openxr_loader.dll path.");
            if (!(unitsPerMeter > 0) || Double.IsInfinity(unitsPerMeter))
                throw new ArgumentOutOfRangeException("unitsPerMeter");
            srp = pipeline;
            requestWarp = spaceWarp && pipeline == null;
            exclusive = ownsExclusiveRoute;
            RequireRoute();
            scale = unitsPerMeter;
            retainTilt = retainGameTilt;
            loader = trustedLoader;
            this.depth = depth;
            reservation = inherited ?? new EngineCallbacks.OpenXRReservation();
            try
            {
                recordOwnerEyes = RecordOwnerEyes;
                selection = new CameraLifetime(new RenderActivity());
                Allocate(ref bootstrap, 1, 1);
                // The owner controls both non-sRGB ARGB32 views. The scheduler
                // freezes the active scene encoding before allowing sRGB fallback.
                scheduler = new Scheduler(trustedLoader, bootstrap, 28,
#if UGEVR_OPENXR_DEPTH
                    depth: depth,
#endif
                    allowSrgbFallback: true, spaceWarp: requestWarp);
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
            if (exclusive == null || !exclusive() || !(srp == null ? ViewmodelPass.BuiltIn : srp.Current) ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new InvalidOperationException("Requires exclusive OpenXR ownership and the selected D3D11 pipeline.");
        }

        internal static bool ValidTarget(RenderTexture target, int width, int height)
        {
            return target && target.IsCreated() && target.width == width && target.height == height &&
                target.format == RenderTextureFormat.ARGB32 && !target.sRGB && target.depth > 0 &&
                target.dimension == TextureDimension.Tex2D && target.antiAliasing == 1 && !target.useMipMap;
        }

        internal static IntPtr Allocate(ref RenderTexture target, int width, int height)
        {
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.hideFlags = HideFlags.HideAndDontSave;
            target.useMipMap = false;
            target.antiAliasing = 1;
            if (!target.Create() || !ValidTarget(target, width, height))
                throw new InvalidOperationException("Could not create a linear ARGB32 OpenXR target.");
            var pointer = target.GetNativeTexturePtr();
            if (pointer == IntPtr.Zero) throw new InvalidOperationException("Missing OpenXR texture pointer.");
            return pointer;
        }

        void CheckLease(Prediction p)
        {
            if (!ValidTarget(left, (int)p.Width, (int)p.Height) || !ValidTarget(right, (int)p.Width, (int)p.Height) ||
                leftPtr == rightPtr ||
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
                if (pass == Scheduler.Pass.Skipped)
                {
                    ++Skipped;
                    if (ResizePending) throw new ResizeRequired();
                }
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
            if (p.Width == 0 || p.Height == 0 || p.Width > SystemInfo.maxTextureSize ||
                p.Height > SystemInfo.maxTextureSize) return false;
            if (eyes != null)
            {
                // Only an actual prediction size change permits a replacement.
                // A lost or mutated texture is still a fatal lease violation.
                var leased = p;
                leased.Width = EyeWidth;
                leased.Height = EyeHeight;
                CheckLease(leased);
                if (p.Width != EyeWidth || p.Height != EyeHeight)
                {
                    ResizePending = true;
                    return false;
                }
            }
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
                EyeWidth = p.Width;
                EyeHeight = p.Height;
                eyes = new OpenXRBuiltInEyes(scheduler, selection, origin, scale, retainTilt, left, right)
                {
                    HiddenArea = HiddenArea,
                    SelectTargets = SelectTargets,
                    Pipeline = srp,
                    OwnsSession = exclusive,
                    CoordinatorHost = CoordinatorHost
                };
            }
            else if (eyes.CoordinatorHost != CoordinatorHost)
            {
                eyes.CoordinatorHost = CoordinatorHost;
            }
            eyes.NearLimitMeters = NearLimitMeters;
            eyes.FarLimitMeters = FarLimitMeters;
            eyes.VrsCamera = VrsCamera;
            PrepareEyeGaze(pair);
            PrepareMotion(pair);
            CheckLease(p);
            eyes.SetTracking(scale, retainTilt);
            bool rendered = eyes.Render(pumpToken, p, pair);
            RequireRoute();
            CheckLease(p);
            if (!rendered) return false;
            pumpScheduled = p.Id;
            FinishMotion(pair);
            if (!selection.Valid(pumpToken)) return false;
            RequireRoute();
            CheckLease(p);
            CapturePose(pair);
            CaptureActions(p.Id);
            l = left;
            r = right;
            return true;
        }

        internal sealed class ResizeRequired : InvalidOperationException
        {
            internal ResizeRequired() : base("OpenXR eye extent changed. Drain before resize.") {}
        }

        // Erased in standalone and hosted copies without the Mono injector.
        partial void PrepareEyeGaze(OpenXRStereo pair);
        partial void PrepareMotion(OpenXRStereo pair);
        partial void FinishMotion(OpenXRStereo pair);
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
            if (Stopping && !ResizePending) throw new InvalidOperationException("OpenXR is stopping.");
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
                return new OpenXRBuiltInOwner(loader, exclusive, scale, retainTilt, srp, depth, reservation, requestWarp)
                {
                    HiddenArea = HiddenArea,
                    NearLimitMeters = NearLimitMeters,
                    FarLimitMeters = FarLimitMeters,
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
                if (srp != null) srp.Dispose();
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
    internal sealed partial class OpenXRBuiltInEyes : OpenXRPredictedCamera
    {
        internal HiddenAreaMeshPass HiddenArea { get; set; }
        readonly Scheduler scheduler;
        readonly Scheduler.RecordEyes recordEyes;
        internal IOpenXRSrpEyes Pipeline { get; set; }
        internal Func<bool> OwnsSession { get; set; }
        internal D3D11VrsCamera VrsCamera { get; set; }

        readonly CameraLifetime selection;
        readonly TrackingOrigin origin;
        double scale;
        bool retainTilt;
        readonly RenderTexture left, right;
        long activeSelectionToken;
        Prediction prediction;
        IntPtr leftPtr, rightPtr;

        internal OpenXRBuiltInEyes(Scheduler scheduler, CameraLifetime selection, TrackingOrigin origin,
            double unitsPerMeter, bool retainGameTilt, RenderTexture left, RenderTexture right)
        {
            if (scheduler == null || selection == null || origin == null)
                throw new ArgumentNullException();
            this.scheduler = scheduler;
            this.recordEyes = RecordEyes;
            this.selection = selection;
            this.origin = origin;
            scale = unitsPerMeter;
            retainTilt = retainGameTilt;
            this.left = left;
            this.right = right;
        }

        internal void SetTracking(double units, bool tilt)
        {
            scale = units;
            retainTilt = tilt;
        }

        partial void BeginHud(OpenXRStereo pair);
        partial void BeforeHudEye(int index);
        partial void DrawHudEye(int index, RenderTexture target);
        partial void RestoreHud();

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
#if UGEVR_OPENXR_DEPTH
            if (capture != null) capture.Dispose();
            capture = null;
#endif
            DestroyEye();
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
            return (OwnsSession == null || OwnsSession()) && selection.Valid(token) &&
                ReferenceEquals(source, selection.Current) &&
                CameraLifetime.DesktopCandidate(source) && (Pipeline == null ? ViewmodelPass.BuiltIn : Pipeline.Current) &&
                (source.clearFlags == CameraClearFlags.Skybox || source.clearFlags == CameraClearFlags.SolidColor) &&
                Ready(left, p) && Ready(right, p) && left != right &&
                left.format == right.format && left.sRGB == right.sRGB;
        }

        internal bool Render(long token, Prediction p, OpenXRStereo pair)
        {
            var source = selection.Current;
            if (!Valid(token, source, p) || !origin.Initialized || origin.Offset == null) return false;
            leftPtr = left.GetNativeTexturePtr();
            rightPtr = right.GetNativeTexturePtr();
            if (leftPtr == IntPtr.Zero || rightPtr == IntPtr.Zero || leftPtr == rightPtr) return false;
            activeSelectionToken = token;
            prediction = p;
            try { return RenderPair(source, pair, origin, scale, retainTilt, left, right, false); }
            finally { RestoreHud(); }
        }

        protected override bool PairCurrent(Camera source)
        {
            // Reject either target being recreated by a render callback.
            if (!Valid(activeSelectionToken, source, prediction) ||
                left.GetNativeTexturePtr() != leftPtr || right.GetNativeTexturePtr() != rightPtr) return false;
#if UGEVR_OPENXR_DEPTH
            scheduler.CheckDepth(left, right);
#endif
            return true;
        }

        protected override void PreparePair(OpenXRStereo pair, float near, float far,
            RenderTexture drawLeft, RenderTexture drawRight)
        {
#if UGEVR_OPENXR_DEPTH
            scheduler.BindDepth(pair.Id, left, right, near, far, scale, Pipeline != null);
            if (scheduler.WarpActive)
            {
                scheduler.SampleWarp(AppAnchor, origin, scale, retainTilt, activeSelectionToken);
                if (capture == null) capture = new CommandBuffer { name = "UGEVR OpenXR motion vectors" };
            }
#endif
            if (Pipeline != null) Pipeline.BeginPair(drawLeft, drawRight);
            else BeginHud(pair);
        }

#if UGEVR_OPENXR_DEPTH
        // A color blit cannot populate the leased D24 attachments.
        protected override bool CanScale { get { return !scheduler.DepthActive; } }
        CommandBuffer capture;
        protected override bool SeparateEyes { get { return scheduler.WarpActive; } }
        protected override bool ViewCurrent() { return scheduler.DepthClipsMatch(eye); }
#endif

        protected override bool TryRenderCustomEye(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            if (Pipeline == null) return false;
#if UGEVR_OPENXR_DEPTH
            scheduler.PrepareSrpDepth(target);
#endif
            Pipeline.Draw(selection.Current, eye, index, HiddenArea, VrsCamera, frame);
            return true;
        }

        protected override void RenderEye(int index, RenderTexture target, Matrix4x4 projection)
        {
            BeforeHudEye(index);
            using (HiddenArea == null ? default(HiddenAreaMeshPass.Scope) : HiddenArea.Begin(eye, target, index))
            using (VrsCamera == null ? default(D3D11VrsCamera.Lease) : VrsCamera.Begin(eye, index, projection))
            {
#if UGEVR_OPENXR_DEPTH
                if (scheduler.WarpActive)
                {
                    eye.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                    eye.nonJitteredProjectionMatrix = projection;
                    capture.Clear();
                    capture.SetRenderTarget(BuiltinRenderTextureType.MotionVectors);
                    scheduler.RecordWarp(capture, index);
                    capture.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                    eye.AddCommandBuffer(CameraEvent.BeforeImageEffects, capture);
                    try { eye.Render(); }
                    finally { eye.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, capture); }
                    if ((eye.depthTextureMode & DepthTextureMode.MotionVectors) == 0 ||
                        !UnityValue.Same(eye.nonJitteredProjectionMatrix, projection))
                        scheduler.InvalidateWarp();
                }
                else
#endif
                    eye.Render();
            }
            DrawHudEye(index, target);
        }
    }
}
