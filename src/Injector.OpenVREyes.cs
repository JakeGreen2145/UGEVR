using System;
using System.Diagnostics;
using System.Globalization;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    string lastSingleContextStatus;

    // OpenVR borrows the game camera and may render a separate HUD. These
    // references are scoped to one pair and never survive on the injector.
    struct OpenVrEyes : IStereoEyePass, IStereoCameraDraw<OpenVrEyes.BorrowedDraw>
    {
        internal OpenVrFrame pair;
        Injector owner => pair.Owner;
        internal Camera camera;
        internal StereoOptics optics;
        internal object pairPipeline;
        internal bool measurePair, pairCaptureEnabled;
        internal OverlayCanvasScope overlays;
        internal CameraCurrentScope currentContext;
        internal CameraState restore;
        internal CameraRestorationPoseRecord cameraPoseDetails;
        internal EyeView eyeView;
        internal EyeJitterScope jitter;
        internal CameraFieldOfViewScope eyeFov;
        internal EyeNearClipScope eyeClip;
        internal EyeFarClipLimit.Pair farClip;
        internal StereoTaaHistory taa;
        internal CaptureRequestAdmission captureAdmission;
        internal string[] hierarchy;
        internal int copiedEyes;
        internal bool subRectActive;
        internal int subRectWidth, subRectHeight;

        public bool Current => pair.Current;

        bool OwnsTargets(RenderTexture left, RenderTexture right) =>
            Current && left && right && left != right && left.IsCreated() && right.IsCreated() &&
            owner.eyes[0] == left && owner.eyes[1] == right;

        internal bool RenderPair(StereoFrameExecutor frame, RenderTexture left, RenderTexture right, out bool topDown)
        {
            topDown = false;
            if (!Current || !frame.AcceptTargets(left, right)) return false;
            var profile = owner.hdrpVrProfile;
            profile?.EnsureSessionQuality();
            using (profile == null ? default(HdrpVrFrameProfile.Scope) : profile.Begin(camera))
            {
                var layout = owner.hdrpRenderer;
                bool paired = TryRenderHdrp(left, right);
                if (!OwnsTargets(left, right) || (layout != null && !UnityPipelineAccess.IsCurrent(owner.resolved.Pipeline.Asset)))
                    return false;
                topDown = paired;
                if (paired)
                {
                    owner.ProtectWorld(left);
                    owner.ProtectWorld(right);
                }
                var progress = paired ? StereoPairProgress.Both : TryExecuteSingleContext(frame, left, right);
                return OwnsTargets(left, right) && frame.Execute(ref this, left, right, progress) &&
                    OwnsTargets(left, right);
            }
        }

        bool TryRenderHdrp(RenderTexture left, RenderTexture right)
        {
            if (owner.hdrpRenderer == null || owner.srpCamera != null || overlays != null || hierarchy != null ||
                owner.useEyeCullingMatrix || (owner.viewport != null && owner.viewport.Stacked) ||
                captureAdmission.CaptureBeforeUi || taa != null || owner.rootEye != null ||
                owner.singleViewScript != null || owner.eyeShadows != null || owner.eyeHdr != null ||
                jitter != null || owner.refineEyeView || owner.refineEyePosition ||
                (owner.srpCoordinator != null && owner.srpCoordinator.Active)) return false;

            while (OwnsTargets(left, right) && owner.hdrpRenderer != null)
            {
                var renderer = owner.hdrpRenderer;
                currentContext.MarkRender(camera);
                if (renderer.Ready && owner.RenderHdrp(renderer, camera, optics, left, right,
                    ref eyeClip, farClip, measurePair, restore.RecordOwnedEyePose)) return true;
                if (renderer.Ready || !ReferenceEquals(renderer, owner.hdrpRenderer)) return false;
                owner.ReleaseHdrpRenderer();
                owner.resolved.Record(renderer.SinglePass ? SessionFeature.HdrpSinglePass :
                    SessionFeature.HdrpMultiPass, true, false, "render_fault");
                if (!owner.hdrpMultiPassFallbackAllowed || !OwnsTargets(left, right) ||
                    !UnityPipelineAccess.IsCurrent(owner.resolved.Pipeline.Asset)) return false;
                owner.InstallMultiPass();
            }
            return false;
        }

        StereoPairProgress SkipSingleContext(string reason)
        {
            if (owner.lastSingleContextStatus != reason)
            {
                owner.lastSingleContextStatus = reason;
                owner.Logger.LogInfo("SRP_SINGLE_CONTEXT_FALLBACK reason=" + reason);
            }
            return StereoPairProgress.None;
        }

        StereoPairProgress TryExecuteSingleContext(StereoFrameExecutor frameExecutor, RenderTexture left, RenderTexture right)
        {
            if (!frameExecutor.SingleContextReady) return StereoPairProgress.None;
            if (!OwnsTargets(left, right))
                return StereoPairProgress.None;

            bool stacked = owner.viewport != null && owner.viewport.Stacked;
            string blocker = stacked ? "camera_stack" : overlays != null ? "overlay" :
                owner.rootEye != null ? "root_eye" : jitter != null ? "jitter" :
                taa != null || owner.outerTaa != null ? "taa_history" :
                owner.eyeShadows != null ? "eye_shadows" : owner.singleViewScript != null ? "single_view" :
                owner.useEyeCullingMatrix ? "eye_culling_matrix" : owner.eyeHdr != null ? "eye_hdr" :
                owner.restoreBorrowedCameraCurrent ? "camera_current" : pairCaptureEnabled ? "capture" : null;
            if (blocker != null) return SkipSingleContext(blocker);

            var bridge = frameExecutor.Host.SingleContextBridge;
            if (bridge == null || !bridge.IsValid) return SkipSingleContext("bridge_invalid");
            var pipeline = owner.srpCamera;
            if (pipeline != null && bridge.PipelineKind != pipeline.Pipeline) return SkipSingleContext("pipeline_changed");

            // Stage the right eye first so the borrowed camera remains on the left.
            var rightView = PrepareSingleContextEye(1, right);
            var leftView = PrepareSingleContextEye(0, left);

            if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 9);
            var outcome = pipeline != null
                ? pipeline.TryRenderPair(camera, eyeView, pairPipeline, ref leftView, ref rightView, frameExecutor, owner.vrsCamera)
                : owner.TryRenderGeneralSrpSingleContextPair(camera, ref leftView, ref rightView, frameExecutor);

            if (outcome == SrpSingleContextOutcome.NotAttempted || outcome == SrpSingleContextOutcome.NotArmed)
            {
                if (subRectActive) camera.rect = new Rect(0, 0, 1, 1);
                return SkipSingleContext(outcome == SrpSingleContextOutcome.NotArmed ? "not_armed" : "camera_pass_declined");
            }

            if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 10);
            if (!Current) return StereoPairProgress.Failed;
            VerifyFarClip(true);
            if (outcome == SrpSingleContextOutcome.CompletedBothEyes)
            {
                owner.lastSingleContextStatus = null;
                camera.rect = new Rect(0, 0, 1, 1);
                owner.ProtectWorld(left);
                owner.ProtectWorld(right);
                if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 14);
                return StereoPairProgress.Both;
            }
            if (outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback)
            {
                SkipSingleContext("left_eye_only");
                camera.rect = new Rect(0, 0, 1, 1);
                owner.ProtectWorld(left);
                if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 11);
                return StereoPairProgress.Left;
            }

            if (subRectActive) camera.rect = new Rect(0, 0, 1, 1);
            return StereoPairProgress.Failed;
        }

        void VerifyFarClip(bool report)
        {
            if (owner.eyeFarClip == null) return;
            farClip.Verify();
            if (!report || owner.farClipReported) return;
            owner.farClipReported = true;
            owner.Logger.LogInfo("EYE_FAR_CLIP generation=" + pair.Generation + " frame=" + pair.Number +
                " beforeUnits=" + Number(farClip.Original) + " eyeUnits=" + Number(farClip.Effective) +
                " unitsPerMeter=" + Number(owner.unitsPerMeter));
        }

        internal StereoFrameExecutor BeginFrame()
        {
            owner.PrepareStereoCamera(camera);
            var host = owner.srpCoordinator;
            if (host == null || !host.Active) return default;
            bool geometry = host.ShadowBridgeReady || host.CullBridgeReady;
            float near = geometry ? (owner.eyeClips.NearMeters > 0 ? eyeClip.EffectiveNear : camera.nearClipPlane) : 0;
            float far = geometry ? (owner.eyeFarClip != null ? farClip.Effective : camera.farClipPlane) : 0;
            return new StereoFrameExecutor(host, camera,
                owner.pairActualEyes[0], geometry ? optics[0].Frustum(near, far) : default,
                owner.pairActualEyes[1], geometry ? optics[1].Frustum(near, far) : default,
                owner.disableOcclusionCulling, requireShadowBridge: true);
        }

        internal BuiltInShadowReuse.PairLease BeginBuiltInShadowReuse()
        {
            var reuse = owner.builtInShadowReuse;
            if (reuse == null || !reuse.IsEnabled || owner.srpCamera != null || !ViewmodelPass.BuiltIn)
                return default(BuiltInShadowReuse.PairLease);
            float near = owner.eyeClips.NearMeters > 0 ? eyeClip.EffectiveNear : camera.nearClipPlane;
            float far = owner.eyeFarClip != null ? farClip.Effective : camera.farClipPlane;
            return reuse.BeginPair(camera,
                owner.pairActualEyes[0], optics[0].Frustum(near, far),
                owner.pairActualEyes[1], optics[1].Frustum(near, far),
                allowUnionCulling: !owner.useEyeCullingMatrix);
        }

        internal void PreparePanel()
        {
            if (overlays != null && overlays.DepthSlice && !String.IsNullOrEmpty(owner.overlaySettings.FullViewCanvas))
            {
                for (int i = 0; i < 2; i++)
                {
                    var eye = optics[i];
                    var eyePose = eye.EyeToHead;
                    var offset = eyePose.Position;
                    overlays.CoverEye(owner.overlaySettings.FullViewCanvas, eye.Frustum(1, 2),
                        new Position(offset.X * owner.unitsPerMeter, offset.Y * owner.unitsPerMeter, offset.Z * owner.unitsPerMeter), eyePose.Rotation);
                }
            }
            long panelStart = measurePair ? Stopwatch.GetTimestamp() : 0;
            if (overlays != null) overlays.PrepareForPair();
            if (measurePair)
            {
                owner.pairTiming.Prepared = Stopwatch.GetTimestamp();
                owner.pairTiming.PanelTicks = owner.pairTiming.Prepared - panelStart;
            }
        }

        void ApplyPose(int i, Transform transform, out Vector3 position, out Quaternion rotation,
            out bool limited, out Vector3? beforeAxis, out Vector3? beforeFinish)
        {
            var pose = owner.pairActualEyes[i];
            position = Vector(pose.Position);
            rotation = QuaternionValue(pose.Rotation);
            transform.position = position;
            transform.rotation = rotation;
            restore.RecordOwnedEyePose();
            limited = false;
            beforeAxis = beforeFinish = null;
            if (!owner.refineEyePosition) return;
            EyePositionRefinement.Apply(transform, pose.Position, (float)owner.unitsPerMeter,
                out limited, out beforeAxis, out beforeFinish);
            restore.RecordOwnedEyePose();
        }

        Matrix4x4 ApplyView(int i, Transform transform, RenderTexture target)
        {
            owner.ReapplyMotionTarget(camera);
            camera.ResetWorldToCameraMatrix();
            eyeClip.Apply();
            if (owner.eyeFarClip != null) farClip.Project(optics[i]);
            else camera.projectionMatrix = EyeCameraProjection.Projection(optics[i], camera.nearClipPlane, camera.farClipPlane, eyeFov);
            // A staged right view is copied into a secondary camera later.
            if (!ReferenceEquals(target, null))
            {
                if (owner.disableOcclusionCulling) camera.useOcclusionCulling = false;
                camera.targetTexture = target;
                if (subRectActive && subRectWidth > 0 && subRectHeight > 0)
                    camera.pixelRect = new Rect(0f, 0f, subRectWidth, subRectHeight);
                else
                    camera.rect = new Rect(0, 0, 1, 1);
            }
            var stable = owner.pairBeforeRenderProjection[i] = camera.projectionMatrix;
            if (owner.refineEyeView) EyeView.Refine(camera, owner.pairActualEyes[i].Position, owner.unitsPerMeter);
            // Preserve the pose Unity actually applied, including float rounding.
            owner.pairActualEyes[i] = new RigidPose(Position(transform.position), Rotation(transform.rotation));
            return stable;
        }

        HiddenAreaMeshPass EyeMask(int i) =>
            owner.DesktopSource == (i == 0 ? SpectatorEye.Left : SpectatorEye.Right) ? null : owner.hiddenArea;

        SrpEyeView PrepareSingleContextEye(int i, RenderTexture target)
        {
            var transform = camera.transform;
            ApplyPose(i, transform, out _, out _, out _, out _, out _);
            var projection = ApplyView(i, transform, i == 0 ? target : null);
            return new SrpEyeView(camera, target, projection, EyeMask(i));
        }

        public bool Draw(int i, RenderTexture target, StereoFrameExecutor frameExecutor)
        {
            if (owner.eyes[i] != target) return false;
            var beforeRenderProjection = owner.pairBeforeRenderProjection;
            var eye = optics[i];
            bool canted = Math.Abs(eye.EyeToHead.Rotation.W) < 0.99999999;
            var eyeTransform = camera.transform;
            ApplyPose(i, eyeTransform, out var targetPosition, out var requestedRotation,
                out var atTranslationLimit, out var beforeAxis, out var beforeFinish);
            if (owner.rootEye != null && i == 0 && pairCaptureEnabled)
            {
                string mismatch = owner.rootEye.UnmatchedParent(eyeTransform);
                if (mismatch != null) owner.Logger.LogInfo("ROOT_EYE_SKIPPED parent=" + CameraDiagnostics.Text(mismatch));
            }
            var rootScope = owner.rootEye == null ? null : owner.rootEye.Begin(eyeTransform, targetPosition, requestedRotation, owner.unitsPerMeter);
            using (rootScope)
            {
                if (rootScope != null) atTranslationLimit = false;
                var stableProjection = ApplyView(i, eyeTransform, target);
                bool stacked = owner.viewport != null && owner.viewport.Stacked;
                Matrix4x4 stackView = stacked ? camera.worldToCameraMatrix : default(Matrix4x4);
                if (hierarchy != null) hierarchy[i] = CameraDiagnostics.EyeHierarchy(eyeTransform, atTranslationLimit, beforeAxis, beforeFinish);
                if (overlays != null) overlays.ApplyEye(i);
                bool separateUi = overlays != null && overlays.HasSeparateUi;
                if (separateUi) PrepareOverlay(i, eye, canted);
                // Copy the stable asymmetric frustum to the effect-free UI
                // camera before applying the shared sample to the scene.
                if (jitter != null)
                {
                    jitter.Apply(beforeRenderProjection[i], separateUi ? owner.overlayCamera : null);
                    beforeRenderProjection[i] = camera.projectionMatrix;
                }
                if (owner.useEyeCullingMatrix) restore.PrepareEyeCulling();
                if (eyeView != null) eyeView.Eye = i;
                currentContext.MarkRender(camera);
                if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 9 + 3 * i);
                try { DrawScene(i, target, frameExecutor, stableProjection, stacked, separateUi); }
                finally { if (subRectActive) camera.rect = new Rect(0, 0, 1, 1); }
                if (eyeView != null) eyeView.Eye = -1;
                if (!Current) return false;
                if (jitter != null) jitter.Verify();
                if (owner.useEyeCullingMatrix) restore.VerifyEyeCulling();
                if (stacked && owner.srpCamera == null)
                {
                    var child = owner.viewport.Viewmodel;
                    if (child == null) throw new InvalidOperationException("Selected viewmodel camera disappeared.");
                    ViewmodelPass.Render(camera, child, target, stackView,
                        EyeCameraProjection.Projection(optics[i], child.nearClipPlane, child.farClipPlane), separateUi ? overlays.UiMask : 0);
                    if (!Current) return false;
                }
                owner.ProtectWorld(target);
                if (overlays != null) overlays.ValidateInactiveCanvases("after game render");
                if (separateUi) DrawOverlay(i, target, canted);
                if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 11 + 3 * i);
                if (overlays != null) overlays.ValidateInactiveCanvases("after UI render");
                if (overlays != null) overlays.RecordAfterRender(i);
            }
            if (rootScope != null && pairCaptureEnabled) owner.Logger.LogInfo("ROOT_EYE_RESTORED eye=" + i);
            if (cameraPoseDetails != null) cameraPoseDetails.Observe(i == 0 ? "after_left_render" : "after_right_render");
            return owner.eyes[i] == target;
        }

        void PrepareOverlay(int i, StereoOptics.Eye eye, bool canted)
        {
            overlays.ValidateLayerExclusive(i == 0 ? "before game left" : "before game right");
            OverlayCameraPass.Prepare(camera, owner.overlayCamera, overlays.UiMask, owner.lightweightUi);
            if (!owner.loggedUiSettings && owner.capturesEnabled)
            {
                owner.Logger.LogInfo("OVERLAY_CAMERA lightweight=" + owner.lightweightUi +
                    " sceneDepth=" + (int)camera.depthTextureMode + " sceneHdr=" + camera.allowHDR + " sceneMsaa=" + camera.allowMSAA +
                    " uiDepth=" + (int)owner.overlayCamera.depthTextureMode + " uiHdr=" + owner.overlayCamera.allowHDR + " uiMsaa=" + owner.overlayCamera.allowMSAA);
                owner.loggedUiSettings = true;
            }
            if (overlays.DepthSlice)
            {
                double depth;
                Position normal;
                var slicePosition = overlays.SliceEye(owner.pairActualEyes[i], !owner.overlaySettings.CopyPanelOnly || canted, out depth, out normal);
                owner.overlayCamera.transform.position = Vector(slicePosition);
                owner.overlayCamera.ResetWorldToCameraMatrix();
                if (owner.refineEyeView)
                {
                    if (eyeView != null) eyeView.RecordSliceBefore(i);
                    var measured = owner.pairActualEyes[i].Position;
                    var center = EyeView.Center(camera.worldToCameraMatrix, measured, owner.unitsPerMeter);
                    EyeView.Refine(owner.overlayCamera, slicePosition + (center - measured) * OverlayPanelGeometry.SliceScale,
                        owner.unitsPerMeter * OverlayPanelGeometry.SliceScale);
                }
                // Center the oblique clip plane on the tracked rig. In
                // large hierarchies the rounded Transform can be tens
                // of micrometers away from the refined scene origin.
                if (canted && owner.refineEyeView)
                    depth = OverlayPanelGeometry.TrackedDepth(overlays.PlaneDistance, eye.EyeToHead.Position.Z * owner.unitsPerMeter);
                float near = (float)(depth * .99), far = (float)(depth * 1.01);
                owner.overlayCamera.nearClipPlane = near;
                owner.overlayCamera.farClipPlane = far;
                owner.overlayCamera.projectionMatrix = EyeCameraProjection.Projection(eye, near, far, null, normal, depth);
                owner.overlayCamera.ResetCullingMatrix();
            }
        }

        void DrawOverlay(int i, RenderTexture target, bool canted)
        {
            overlays.ValidateLayerExclusive(i == 0 ? "after game left" : "after game right");
            if (captureAdmission.CaptureBeforeUi)
            {
                Graphics.CopyTexture(target, owner.beforeUiEyes[i]);
                ++copiedEyes;
            }
            currentContext.MarkRender(owner.overlayCamera);
            if (eyeView != null) eyeView.SliceEye = i;
            if (owner.overlaySettings.CopyPanelOnly || overlays.UsesScreenPanel)
                owner.RenderPanelRegion(overlays, i, canted, captureAdmission.CaptureBeforeUi && owner.overlaySettings.CaptureUncroppedUi);
            else overlays.RenderUiEye(i);
            if (eyeView != null) eyeView.SliceEye = -1;
            overlays.ValidateLayerExclusive(i == 0 ? "after UI left" : "after UI right");
        }

        void DrawScene(int i, RenderTexture target, StereoFrameExecutor frameExecutor,
            Matrix4x4 stableProjection, bool stacked, bool separateUi)
        {
            // SpectatorOutput blits this very texture, including lens-hidden pixels.
            var features = new StereoDrawFeatures(EyeMask(i), owner.vrsCamera);
            var shadows = owner.eyeShadows == null ? null : owner.eyeShadows.Begin(owner.unitsPerMeter, i);
            using (shadows)
            {
                if (owner.srpCamera != null)
                {
                    var child = stacked ? owner.viewport.Viewmodel : null;
                    if (stacked && !child) throw new InvalidOperationException("Selected URP overlay disappeared.");
                    owner.srpCamera.RenderEye(camera, eyeView, pairPipeline, i, frameExecutor, features, stableProjection,
                        child, stacked ? EyeCameraProjection.Projection(optics[i], child.nearClipPlane, child.farClipPlane) : default);
                }
                else DrawBuiltIn(i, target, frameExecutor, features, stableProjection, separateUi);
            }
            if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 10 + 3 * i);
            if (shadows != null && shadows.Overridden)
                owner.Logger.LogWarning("Game changed shadow distance during eye rendering. Leaving game settings in control.");
            if (captureAdmission.CaptureBeforeUi)
                owner.Logger.LogInfo("EYE_SHADOW eye=" + i + " applied=" + (shadows == null ? "unchanged" : shadows.Applied.ToString(CultureInfo.InvariantCulture)) +
                    " after=" + QualitySettings.shadowDistance.ToString(CultureInfo.InvariantCulture));
        }

        void DrawBuiltIn(int i, RenderTexture target, StereoFrameExecutor frameExecutor, StereoDrawFeatures features,
            Matrix4x4 stableProjection, bool separateUi)
        {
            using (taa == null ? default(StereoTaaHistory.Pass) : taa.BeginEye(i, owner.pairBeforeRenderProjection[i]))
            using (owner.eyeHdr == null ? default(EyeHdrOverride.Draw) : owner.eyeHdr.Begin(camera))
            using (var script = owner.singleViewScript == null ? default(SingleViewScript.Draw) : owner.singleViewScript.Begin(camera))
            {
                frameExecutor.RenderCamera(ref this, new BorrowedDraw
                {
                    Target = target, Features = features, Projection = stableProjection,
                    CaptureOpaque = i == 0 && separateUi && captureAdmission.CaptureBeforeUi && owner.captureOpaqueLeft,
                    Script = script
                }, i, camera);
            }
        }

        internal struct BorrowedDraw
        {
            internal RenderTexture Target;
            internal StereoDrawFeatures Features;
            internal Matrix4x4 Projection;
            internal bool CaptureOpaque;
            internal SingleViewScript.Draw Script;
        }

        bool IStereoCameraDraw<BorrowedDraw>.Render(int i, BorrowedDraw draw, SrpCoordinatorRuntimeHost.EyeLease lease)
        {
            bool rerenderUnverifiedEye1 = false;
            using (var shadowReuse = owner.builtInShadowReuse == null
                ? default(BuiltInShadowReuse.EyeLease)
                : owner.builtInShadowReuse.BeginEye(i, camera))
            {
                using (draw.Features.Begin(camera, draw.Target, i, draw.Projection))
                {
                    if (draw.CaptureOpaque) owner.RenderWithOpaqueCapture(camera, overlays);
                    else if (overlays != null) overlays.RenderGameEye(i); else camera.Render();
                }
                if (shadowReuse.Active && !shadowReuse.CompleteEye() &&
                    shadowReuse.Action == BuiltInShadowReuseAction.ReuseEye1)
                {
                    rerenderUnverifiedEye1 = true;
                }
            }
            // If Eye 1 shadow reuse failed replacement proof, all light/buffer/global mutations
            // have now been unwound; re-render Eye 1 normally so shadows are never missing.
            if (rerenderUnverifiedEye1)
            {
                using (draw.Features.Begin(camera, draw.Target, i, draw.Projection))
                {
                    if (overlays != null) overlays.RenderGameEye(i); else camera.Render();
                }
            }
            draw.Script.Verify();
            VerifyFarClip(i == 1);
            if (taa != null) taa.VerifyEye();
            if (owner.outerTaa != null && captureAdmission.CaptureBeforeUi) owner.outerTaa.Observe(i);
            return true;
        }
    }

    SrpSingleContextOutcome TryRenderGeneralSrpSingleContextPair(Camera eye0,
        ref SrpEyeView left, ref SrpEyeView right, StereoFrameExecutor frameExecutor)
    {
        var bridge = frameExecutor.Host.SingleContextBridge;
        if (bridge == null || !bridge.IsValid) return SrpSingleContextOutcome.NotAttempted;
        var kind = bridge.PipelineKind;
        if (kind != RenderPipelineKind.Universal && kind != RenderPipelineKind.HighDefinition)
            return SrpSingleContextOutcome.NotAttempted;

        if (srpSingleContextSession == null)
        {
            srpSingleContextSession = SrpSingleContextEyeSession.TryCreate();
            if (srpSingleContextSession == null) return SrpSingleContextOutcome.NotAttempted;
        }
        if (srpSecondaryEye == null || srpSecondaryEyeKind != kind)
        {
            srpSecondaryEye?.Dispose();
            srpSecondaryEye = new SrpSecondaryEyeCamera(kind);
            srpSecondaryEyeKind = kind;
            if (!srpSecondaryEye.IsValid)
            {
                srpSecondaryEye.Dispose();
                srpSecondaryEye = null;
                srpSecondaryEyeKind = RenderPipelineKind.BuiltIn;
                return SrpSingleContextOutcome.NotAttempted;
            }
        }
        Camera eye1;
        if (!srpSecondaryEye.Prepare(eye0, right.Target, right.Position, right.Rotation, right.View, right.Projection,
            requireNoPostProcessing: false, disableOcclusionCulling: frameExecutor.DisableOcclusion, out eye1))
            return SrpSingleContextOutcome.NotAttempted;

        try
        {
            var pipeline = UnityPipelineAccess.GetPipeline?.Invoke();
            var outcome = srpSingleContextSession.ExecuteCameras(frameExecutor, bridge, eye0, eye1,
                ref left, ref right, vrsCamera);
            if ((outcome == SrpSingleContextOutcome.CompletedBothEyes || outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback) &&
                pipeline != null && !UnityPipelineAccess.IsCurrent(pipeline))
                return SrpSingleContextOutcome.FailedMidPair;
            return outcome;
        }
        finally { srpSecondaryEye?.ReleaseTarget(); }
    }
}
