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
    // Zero-allocation contract bridging OpenXR Built-in eye rendering to
    // BuiltInShadowReuse without coupling standalone C# 5 fixtures to it.
    internal interface IOpenXrBuiltInShadowReuse
    {
        bool IsEnabled { get; }
        bool BeginOpenXrPair(Camera camera, RigidPose leftPose, EyeFrustum leftFrustum,
            RigidPose rightPose, EyeFrustum rightFrustum, bool allowUnionCulling, out long pairToken);
        void EndOpenXrPair(long pairToken);
        bool BeginOpenXrEye(int eyeIndex, Camera camera, out long eyeToken, out bool isEye1Reuse);
        bool CompleteOpenXrEye(long eyeToken);
        void EndOpenXrEye(long eyeToken);
    }

    // The controlled player owns the route reservation and drives this on the Unity thread.
    internal sealed partial class OpenXRBuiltInOwner
    {
        readonly Thread thread = Thread.CurrentThread;
        readonly Func<bool> exclusive;
        readonly string loader;
        readonly DepthSettings? depth;
        readonly object reservation;
        readonly Scheduler scheduler;
        readonly Scheduler.RecordEyes recordOwnerEyes;
        readonly CameraLifetime selection;
        readonly TrackingOrigin origin = new TrackingOrigin();
        double scale;
        bool retainTilt;
        readonly IOpenXRSrpEyes srp;
        readonly bool requestWarp;
#if UGEVR_OPENXR_DEPTH
        readonly OpenXrSpaceWarpMode warpMode;
        readonly string warpUnavailableReason;
#endif
        internal EyeClipLimits ClipLimits { get; set; }
        internal uint EyeWidth { get; private set; }
        internal uint EyeHeight { get; private set; }
        internal bool ResizePending { get; private set; }
        OpenXRBuiltInEyes eyes;
        internal HiddenAreaMeshPass HiddenArea { get; set; }
        internal Func<int, int, EyeTargetSet> SelectTargets { get; set; }
        internal Func<EyeTargetSize> SelectSubRect { get; set; }
        RenderTexture bootstrap, left, right;
        StereoHandles handles;
        bool active, requireFullCleanup;
        ulong calibratedGeneration;
        long pumpToken;
#if UGEVR_OPENXR_DEPTH
        long lastWarpCameraToken;
#endif
        OpenXRD3D11Handoff.Frame pumpScheduled;

        internal bool Stopping { get; private set; }
        internal bool Drained { get; private set; }
        internal bool WarpRequested { get { return requestWarp; } }
        internal int WarpState
        {
            get
            {
#if UGEVR_OPENXR_DEPTH
                return scheduler.WarpState;
#else
                return -1;
#endif
            }
        }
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
        internal IOpenXrBuiltInShadowReuse BuiltInShadows { get; set; }

        internal OpenXRBuiltInOwner(string trustedLoader, Func<bool> ownsExclusiveRoute,
            double unitsPerMeter, bool retainGameTilt, IOpenXRSrpEyes pipeline = null, DepthSettings? depth = null,
            EngineCallbacks injector = null, bool spaceWarp = false)
            : this(trustedLoader, ownsExclusiveRoute, unitsPerMeter, retainGameTilt, pipeline, depth, injector, null, spaceWarp
#if UGEVR_OPENXR_DEPTH
                , spaceWarp ? OpenXrSpaceWarpMode.Always : OpenXrSpaceWarpMode.Off, null
#endif
            ) {}

#if UGEVR_OPENXR_DEPTH
        internal OpenXRBuiltInOwner(string trustedLoader, Func<bool> ownsExclusiveRoute,
            double unitsPerMeter, bool retainGameTilt, IOpenXRSrpEyes pipeline, DepthSettings? depth,
            EngineCallbacks injector, OpenXrSpaceWarpMode spaceWarpMode, string spaceWarpUnavailableReason = null)
            : this(trustedLoader, ownsExclusiveRoute, unitsPerMeter, retainGameTilt, pipeline, depth, injector, null,
                spaceWarpMode != OpenXrSpaceWarpMode.Off && String.IsNullOrEmpty(spaceWarpUnavailableReason),
                spaceWarpMode, spaceWarpUnavailableReason) {}

        internal OpenXrSpaceWarpDiagnostics ReadSpaceWarpDiagnostics()
        {
            return scheduler.ReadSpaceWarpDiagnostics();
        }

        internal bool SpaceWarpEngaged { get { return scheduler.WarpEngaged; } }

        internal void NotifySpaceWarpPaused(string reason)
        {
            scheduler.NotifyWarpPause(reason);
        }

        internal void NotifySpaceWarpFault(string reason)
        {
            scheduler.NotifyWarpFault(reason);
        }

        internal void PollSpaceWarpOutcome()
        {
            scheduler.PollNativeWarpOutcome();
        }
#endif

        OpenXRBuiltInOwner(string trustedLoader, Func<bool> ownsExclusiveRoute,
            double unitsPerMeter, bool retainGameTilt, IOpenXRSrpEyes pipeline, DepthSettings? depth,
            EngineCallbacks injector, OpenXRBuiltInOwner previous, bool spaceWarp
#if UGEVR_OPENXR_DEPTH
            , OpenXrSpaceWarpMode spaceWarpMode, string spaceWarpUnavailableReason
#endif
        )
        {
            if (!OpenXRStartup.ValidPath(trustedLoader))
                throw new ArgumentException("Supply a trusted absolute local openxr_loader.dll path.");
            if (!(unitsPerMeter > 0) || Double.IsInfinity(unitsPerMeter))
                throw new ArgumentOutOfRangeException("unitsPerMeter");
            srp = pipeline;
            requestWarp = spaceWarp && SupportsWarp(pipeline);
#if UGEVR_OPENXR_DEPTH
            warpMode = spaceWarpMode;
            warpUnavailableReason = spaceWarpMode != OpenXrSpaceWarpMode.Off && !SupportsWarp(pipeline) &&
                String.IsNullOrEmpty(spaceWarpUnavailableReason)
                ? "unsupported_pipeline"
                : spaceWarpUnavailableReason;
#endif
            exclusive = ownsExclusiveRoute;
            RequireRoute();
            scale = unitsPerMeter;
            retainTilt = retainGameTilt;
            loader = trustedLoader;
            this.depth = depth;
            // Direct hosts own a reservation. The injector holds its own through
            // replacement and managed hook cleanup, even after native drain.
            if (previous != null) reservation = previous.reservation;
            else if (injector != null)
            {
                if (!injector.OwnsStandalone) throw new InvalidOperationException("Missing standalone session.");
            }
            else if ((reservation = EngineCallbacks.TryReserve()) == null)
                throw new InvalidOperationException("Another UGEVR route owns this Unity domain.");
            try
            {
                recordOwnerEyes = RecordOwnerEyes;
                selection = new CameraLifetime(new RenderActivity());
                IntPtr unused;
                bootstrap = OpenXREyeTarget.Create(1, 1, out unused);
                // The owner controls both non-sRGB ARGB32 views. The scheduler
                // freezes the active scene encoding before allowing sRGB fallback.
#if UGEVR_OPENXR_DEPTH
                scheduler = new Scheduler(trustedLoader, bootstrap, 28,
                    allowSrgbFallback: true, depth: depth,
                    spaceWarpMode: warpMode, spaceWarpUnavailableReason: warpUnavailableReason);
#else
                scheduler = new Scheduler(trustedLoader, bootstrap, 28,
                    allowSrgbFallback: true, spaceWarp: requestWarp);
#endif
            }
            catch
            {
                if (selection != null) selection.Dispose();
                OpenXREyeTarget.Retire(bootstrap);
                if (previous == null) EngineCallbacks.Release(reservation);
                throw;
            }
        }

        internal static bool SupportsWarp(IOpenXRSrpEyes pipeline)
        {
            return pipeline == null || pipeline.Kind == RenderPipelineKind.Universal ||
                pipeline.Kind == RenderPipelineKind.HighDefinition;
        }

        void RequireRoute()
        {
            if (exclusive == null || !exclusive() || !(srp == null ? ViewmodelPass.BuiltIn : srp.Current) ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new InvalidOperationException("Requires exclusive OpenXR ownership and the selected D3D11 pipeline.");
        }

        void CheckLease()
        {
            if (!OpenXREyeTarget.Current(left, right, handles, (int)EyeWidth, (int)EyeHeight, false))
                throw new InvalidOperationException("OpenXR target lease changed. Drain before replacement.");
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
#if UGEVR_OPENXR_DEPTH
                if (pumpToken != 0 && pumpToken != lastWarpCameraToken)
                {
                    if (lastWarpCameraToken != 0)
                        scheduler.ResetWarpFaultCircuitBreaker();
                    lastWarpCameraToken = pumpToken;
                }
#endif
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
                CheckLease();
                if (p.Width != EyeWidth || p.Height != EyeHeight)
                {
                    ResizePending = true;
#if UGEVR_OPENXR_DEPTH
                    scheduler.NotifyWarpFault("target_resize");
#endif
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
                IntPtr leftPtr, rightPtr;
                left = OpenXREyeTarget.Create((int)p.Width, (int)p.Height, out leftPtr);
                right = OpenXREyeTarget.Create((int)p.Width, (int)p.Height, out rightPtr);
                handles = new StereoHandles(leftPtr, rightPtr);
                EyeWidth = p.Width;
                EyeHeight = p.Height;
                CheckLease();
                eyes = new OpenXRBuiltInEyes(scheduler, selection, origin, scale, retainTilt, left, right)
                {
                    HiddenArea = HiddenArea,
                    SelectTargets = SelectTargets,
                    SelectSubRect = SelectSubRect,
                    Pipeline = srp,
                    OwnsSession = exclusive,
                    CoordinatorHost = CoordinatorHost,
                    BuiltInShadows = BuiltInShadows
                };
            }
            else if (eyes.CoordinatorHost != CoordinatorHost)
            {
                eyes.CoordinatorHost = CoordinatorHost;
            }
            eyes.SelectSubRect = SelectSubRect;
            eyes.ClipLimits = ClipLimits;
            eyes.VrsCamera = VrsCamera;
            eyes.BuiltInShadows = BuiltInShadows;
            PrepareEyeGaze(pair);
            PrepareMotion(pair);
            CheckLease();
            eyes.SetTracking(scale, retainTilt);
            IDisposable editor = null;
            bool capturedActions = false;
            BeginAgentEditor(pair, ref editor, ref capturedActions);
            bool rendered;
            using (editor) rendered = eyes.Render(pumpToken, p, pair);
            RequireRoute();
            CheckLease();
            if (!rendered) return false;
            pumpScheduled = p.Id;
            FinishMotion(pair);
            if (!selection.Valid(pumpToken)) return false;
            RequireRoute();
            CheckLease();
            CapturePose(pair);
            if (!capturedActions) CaptureActions(p.Id);
            l = left;
            r = right;
            return true;
        }

        internal sealed class ResizeRequired : InvalidOperationException
        {
            internal ResizeRequired() : base("OpenXR eye extent changed. Drain before resize.") {}
        }

        // Erased in standalone and hosted copies without the Mono injector.
        partial void BeginAgentEditor(OpenXRStereo pair, ref IDisposable scope, ref bool capturedActions);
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

        internal Host.Status DrainWithFlush(Action flush, bool replacing = false)
        {
            if (!Drain(replacing))
            {
                active = true;
                try { flush(); }
                finally { active = false; }
                if (!Drain(replacing)) throw new InvalidOperationException("Render drain not acknowledged.");
            }
            Host.Status final;
            if (!Read(out final)) throw new InvalidOperationException("Missing final host status.");
            return final;
        }

        // Only the successor may release the reservation after a successful handoff.
        internal OpenXRBuiltInOwner Replace(Action flush, Action<Host.Status> verify)
        {
            CheckThread();
            if (Drained || (Stopping && !ResizePending)) throw new InvalidOperationException("OpenXR is stopping.");
            RequireRoute();
            // A terminal cleanup retry must not relax the replacement checks.
            requireFullCleanup = true;
            var final = DrainWithFlush(flush, true);
            try
            {
                verify(final);
                return new OpenXRBuiltInOwner(loader, exclusive, scale, retainTilt, srp, depth, null, this, requestWarp
#if UGEVR_OPENXR_DEPTH
                    , warpMode, warpUnavailableReason
#endif
                )
                {
                    HiddenArea = HiddenArea,
                    ClipLimits = ClipLimits,
                    CoordinatorHost = CoordinatorHost,
                    BuiltInShadows = BuiltInShadows
                };
            }
            catch
            {
                EngineCallbacks.Release(reservation);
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
                OpenXREyeTarget.Retire(right);
                OpenXREyeTarget.Retire(left);
                OpenXREyeTarget.Retire(bootstrap);
                right = left = bootstrap = null;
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
                if (!replacing) EngineCallbacks.Release(reservation);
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
        internal IOpenXrBuiltInShadowReuse BuiltInShadows { get; set; }

        readonly CameraLifetime selection;
        readonly TrackingOrigin origin;
        double scale;
        bool retainTilt;
        readonly RenderTexture left, right;
        long activeSelectionToken;
        Prediction prediction;
        StereoHandles handles;
        IOpenXrBuiltInShadowReuse activeShadows;
        long activeShadowPairToken;

        struct ShadowEyeScope : IDisposable
        {
            IOpenXrBuiltInShadowReuse owner;
            readonly long token;
            internal readonly bool IsEye1Reuse;

            internal bool Active { get { return owner != null; } }

            internal ShadowEyeScope(IOpenXrBuiltInShadowReuse owner, long token, bool isEye1Reuse)
            {
                this.owner = owner;
                this.token = token;
                IsEye1Reuse = isEye1Reuse;
            }

            internal bool CompleteEye()
            {
                return owner == null || owner.CompleteOpenXrEye(token);
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    IOpenXrBuiltInShadowReuse current = owner;
                    owner = null;
                    current.EndOpenXrEye(token);
                }
            }
        }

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
        partial void RestoreHud(ref bool rejected);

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
            handles = new StereoHandles(left, right);
            if (!handles.Valid) return false;
            activeSelectionToken = token;
            prediction = p;
            bool rendered = false;
            bool hudRejected = false;
            try
            {
                rendered = RenderPair(source, pair, origin, scale, retainTilt, left, right, false);
                if (rendered) scheduler.SetSubRect(ActiveSubRectWidth, ActiveSubRectHeight);
            }
            catch (ScreenUiChangedException) { return false; }
            finally
            {
                try { EndShadowPair(); }
                finally { RestoreHud(ref hudRejected); }
            }
            return !hudRejected && rendered;
        }

        void BeginShadowPair(OpenXRStereo pair, float near, float far)
        {
            EndShadowPair();
            IOpenXrBuiltInShadowReuse shadows = BuiltInShadows;
            // Activate only on Built-in pipeline with a single shared eye camera
            // (SpaceWarp engages SeparateEyes, which uses distinct left/right cameras).
            if (shadows == null || !shadows.IsEnabled || Pipeline != null ||
                SeparateEyes || CoordinatorHost != null || !ViewmodelPass.BuiltIn)
                return;
            RigidPose leftPose = pair.ComposeEye(0, AppAnchor, origin, scale, retainTilt);
            RigidPose rightPose = pair.ComposeEye(1, AppAnchor, origin, scale, retainTilt);
            EyeFrustum leftFrustum = pair.Left.Frustum(near, far);
            EyeFrustum rightFrustum = pair.Right.Frustum(near, far);
            long pairToken;
            if (shadows.BeginOpenXrPair(eye, leftPose, leftFrustum, rightPose, rightFrustum, true, out pairToken) &&
                pairToken != 0L)
            {
                activeShadows = shadows;
                activeShadowPairToken = pairToken;
            }
        }

        void EndShadowPair()
        {
            IOpenXrBuiltInShadowReuse shadows = activeShadows;
            long pairToken = activeShadowPairToken;
            activeShadows = null;
            activeShadowPairToken = 0L;
            if (shadows != null && pairToken != 0L)
                shadows.EndOpenXrPair(pairToken);
        }

        ShadowEyeScope BeginShadowEye(int index)
        {
            IOpenXrBuiltInShadowReuse shadows = activeShadows;
            if (shadows == null || activeShadowPairToken == 0L)
                return default(ShadowEyeScope);
            long eyeToken;
            bool isEye1Reuse;
            if (!shadows.BeginOpenXrEye(index, eye, out eyeToken, out isEye1Reuse) || eyeToken == 0L)
                return default(ShadowEyeScope);
            return new ShadowEyeScope(shadows, eyeToken, isEye1Reuse);
        }

        CustomEyeResult TryRenderBuiltInShadowEye(int index, RenderTexture target)
        {
            if (activeShadows == null || activeShadowPairToken == 0L)
                return CustomEyeResult.Unhandled;
            ShadowEyeScope shadow = BeginShadowEye(index);
            if (!shadow.Active)
                return CustomEyeResult.Unhandled;
            Matrix4x4 projection = eye.projectionMatrix;
            bool rerenderUnverifiedEye1 = false;
            using (shadow)
            {
                BeforeHudEye(index);
                using (DrawFeatures.Begin(eye, target, index, projection))
                {
                    eye.Render();
                }
                if (!shadow.CompleteEye() && shadow.IsEye1Reuse)
                    rerenderUnverifiedEye1 = true;
            }
            // If Eye 1 shadow reuse failed replacement proof, all light/buffer/global
            // mutations have now been unwound; re-render Eye 1 normally so shadows are never missing.
            // If the pair or view became invalid during the first Eye 1 render, abort instead of
            // returning Unhandled (which would trigger an ordinary camera render on the invalid eye).
            if (rerenderUnverifiedEye1)
            {
                if (!PairCurrent(selection.Current) || !ViewCurrent())
                    return CustomEyeResult.Aborted;
                using (DrawFeatures.Begin(eye, target, index, projection))
                {
                    eye.Render();
                }
            }
            DrawHudEye(index, target);
            return CustomEyeResult.Rendered;
        }

        protected override bool PairCurrent(Camera source)
        {
            // Reject either target being recreated by a render callback.
            if (!Valid(activeSelectionToken, source, prediction) || !handles.Current(left, right)) return false;
#if UGEVR_OPENXR_DEPTH
            scheduler.CheckDepth(left, right, handles);
#endif
            return true;
        }

        protected override void PreparePair(OpenXRStereo pair, float near, float far,
            RenderTexture drawLeft, RenderTexture drawRight)
        {
#if UGEVR_OPENXR_DEPTH
            scheduler.BindDepth(pair.Id, left, right, near, far, scale, Pipeline != null);
            if (scheduler.WarpEngaged)
            {
                scheduler.SampleAdaptiveWarp(AppAnchor, origin, scale, retainTilt, activeSelectionToken);
                if (scheduler.WarpEngaged)
                {
                    if (capture == null) capture = new CommandBuffer { name = "UGEVR OpenXR motion vectors" };
                    if (Pipeline != null && srpMotion == null) srpMotion = new OpenXRSrpMotion();
                }
                else if (capture != null) capture.Clear();
            }
            else if (capture != null) capture.Clear();
#endif
            if (Pipeline != null)
            {
                Pipeline.BeginPair(drawLeft, drawRight);
            }
            else
            {
                BeginHud(pair);
                BeginShadowPair(pair, near, far);
            }
        }

#if UGEVR_OPENXR_DEPTH
        // A color blit cannot populate the leased D24 attachments when depth or SpaceWarp is actively submitted.
        protected override bool CanScale { get { return !scheduler.DepthSubmissionRequired && !scheduler.WarpEngaged; } }
        protected override bool CanSubRect { get { return !scheduler.DepthActive && !scheduler.WarpEngaged; } }
        CommandBuffer capture;
        OpenXRSrpMotion srpMotion;
        protected override bool SeparateEyes { get { return scheduler.WarpEngaged; } }
        protected override bool ViewCurrent() { return scheduler.DepthClipsMatch(eye); }
#endif

        StereoDrawFeatures DrawFeatures { get { return new StereoDrawFeatures(HiddenArea, VrsCamera); } }

        protected override bool CanRenderSingleContext
        {
            get { return !SeparateEyes && Pipeline is IOpenXRSingleContextEyes; }
        }

        protected override SrpSingleContextOutcome TryRenderSingleContextPair(Camera source,
            Camera leftView, Camera rightView, StereoFrameExecutor frame)
        {
#if UGEVR_OPENXR_DEPTH
            if (scheduler.WarpEngaged || !scheduler.DepthClipsMatch(leftView) || !scheduler.DepthClipsMatch(rightView))
                return SrpSingleContextOutcome.FailedMidPair;
            if (scheduler.DepthSubmissionRequired)
            {
                frame.RequireEyeDepthTargets = true;
                scheduler.PrepareSrpDepth(leftView.targetTexture);
                scheduler.PrepareSrpDepth(rightView.targetTexture);
            }
#endif
            return ((IOpenXRSingleContextEyes)Pipeline).TryRenderSingleContextPair(
                source, leftView, rightView, DrawFeatures, frame);
        }

        protected override CustomEyeResult TryRenderCustomEye(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            if (Pipeline == null) return TryRenderBuiltInShadowEye(index, target);
#if UGEVR_OPENXR_DEPTH
            if (scheduler.DepthSubmissionRequired || scheduler.WarpEngaged)
                scheduler.PrepareSrpDepth(target);
            if (scheduler.WarpEngaged)
            {
                var source = selection.Current;
                var projection = eye.projectionMatrix;
                bool armed = srpMotion.Begin();
                try
                {
                    var rendered = Pipeline.Draw(source, eye, index, DrawFeatures, frame, armed);
                    if (!armed || !srpMotion.Capture(scheduler, capture, index, source, rendered, target, projection))
                        scheduler.InvalidateWarpFrame("motion_vector_invalid");
                }
                finally { srpMotion.Restore(); }
                return CustomEyeResult.Rendered;
            }
#endif
            Pipeline.Draw(selection.Current, eye, index, DrawFeatures, frame, false);
            return CustomEyeResult.Rendered;
        }

        protected override void RenderEye(int index, RenderTexture target, Matrix4x4 projection)
        {
            BeforeHudEye(index);
            using (DrawFeatures.Begin(eye, target, index, projection))
            {
#if UGEVR_OPENXR_DEPTH
                if (scheduler.WarpEngaged)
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
                        scheduler.InvalidateWarpFrame("motion_vector_invalid");
                }
                else
#endif
                    eye.Render();
            }
            DrawHudEye(index, target);
        }
    }
}
