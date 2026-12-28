using System;
using System.Diagnostics;
using System.Globalization;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    // OpenVR borrows the game camera and may render a separate HUD. These
    // references are scoped to one pair and never survive on the injector.
    struct OpenVrEyes : IStereoEyePass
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
                bool paired = TryRenderHdrp(left, right);
                if (!OwnsTargets(left, right)) return false;
                topDown = paired;
                if (paired)
                {
                    owner.ProtectWorld(left);
                    owner.ProtectWorld(right);
                    return Current;
                }
                bool rendered;
                if (TryExecuteSingleContext(frame, left, right, out rendered)) return rendered;
                return frame.Execute(ref this, left, right);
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
                owner.resolved.Record(renderer is HdrpSinglePassStereo ? SessionFeature.HdrpSinglePass :
                    SessionFeature.HdrpMultiPass, true, false, "render_fault");
                if (!owner.hdrpMultiPassFallbackAllowed || !OwnsTargets(left, right)) return false;
                owner.InstallMultiPass();
            }
            return false;
        }

        internal bool TryExecuteSingleContext(StereoFrameExecutor frameExecutor, RenderTexture left, RenderTexture right, out bool renderedBoth)
        {
            renderedBoth = false;
            if (!frameExecutor.SingleContextReady) return false;
            if (!OwnsTargets(left, right))
                return false;

            bool stacked = owner.viewport != null && owner.viewport.Stacked;
            if (stacked || overlays != null || owner.rootEye != null || jitter != null || taa != null ||
                owner.outerTaa != null || owner.eyeShadows != null || owner.singleViewScript != null ||
                owner.useEyeCullingMatrix || owner.eyeHdr != null || owner.restoreBorrowedCameraCurrent ||
                pairCaptureEnabled)
                return false;

            var bridge = frameExecutor.Host.SingleContextBridge;
            if (bridge == null || !bridge.IsValid) return false;
            var hd = owner.srpCamera as HighDefinitionCameraPass;
            var urp = owner.srpCamera as UniversalCameraPass;
            if (hd != null && bridge.PipelineKind != RenderPipelineKind.HighDefinition) return false;
            if (urp != null && bridge.PipelineKind != RenderPipelineKind.Universal) return false;

            var actualEyes = owner.pairActualEyes;
            var beforeRenderProjection = owner.pairBeforeRenderProjection;
            var eyeTransform = camera.transform;

            // Prepare Eye 1 pose, view, and projection first so Eye 0 remains active on `camera`.
            // Record owned pose immediately after each transform mutation so any subsequent
            // fallible operation (refinement, clip, projection) still unwinds to the saved desktop pose.
            Vector3 rightPos = Vector(actualEyes[1].Position);
            Quaternion rightRot = QuaternionValue(actualEyes[1].Rotation);
            eyeTransform.position = rightPos;
            eyeTransform.rotation = rightRot;
            restore.RecordOwnedEyePose();
            if (owner.refineEyePosition)
            {
                bool unusedLimit;
                Vector3? unusedA, unusedB;
                EyePositionRefinement.Apply(eyeTransform, actualEyes[1].Position,
                    (float)owner.unitsPerMeter, out unusedLimit, out unusedA, out unusedB);
                restore.RecordOwnedEyePose();
            }
            owner.ReapplyMotionTarget(camera);
            camera.ResetWorldToCameraMatrix();
            eyeClip.Apply();
            if (owner.eyeFarClip != null) farClip.Project(optics[1]);
            else camera.projectionMatrix = EyeCameraProjection.Projection(optics[1], camera.nearClipPlane, camera.farClipPlane, eyeFov);
            Matrix4x4 rightProj = camera.projectionMatrix;
            beforeRenderProjection[1] = rightProj;
            if (owner.refineEyeView) EyeView.Refine(camera, actualEyes[1].Position, owner.unitsPerMeter);
            Matrix4x4 rightView = camera.worldToCameraMatrix;
            rightPos = eyeTransform.position;
            rightRot = eyeTransform.rotation;
            actualEyes[1] = new RigidPose(Position(rightPos), Rotation(rightRot));

            // Prepare Eye 0 pose, view, projection, and target on `camera`.
            Vector3 leftPos = Vector(actualEyes[0].Position);
            Quaternion leftRot = QuaternionValue(actualEyes[0].Rotation);
            eyeTransform.position = leftPos;
            eyeTransform.rotation = leftRot;
            restore.RecordOwnedEyePose();
            if (owner.refineEyePosition)
            {
                bool unusedLimit;
                Vector3? unusedA, unusedB;
                EyePositionRefinement.Apply(eyeTransform, actualEyes[0].Position,
                    (float)owner.unitsPerMeter, out unusedLimit, out unusedA, out unusedB);
                restore.RecordOwnedEyePose();
            }
            owner.ReapplyMotionTarget(camera);
            camera.ResetWorldToCameraMatrix();
            eyeClip.Apply();
            if (owner.eyeFarClip != null) farClip.Project(optics[0]);
            else camera.projectionMatrix = EyeCameraProjection.Projection(optics[0], camera.nearClipPlane, camera.farClipPlane, eyeFov);
            if (owner.disableOcclusionCulling) camera.useOcclusionCulling = false;
            camera.targetTexture = left;
            if (subRectActive && subRectWidth > 0 && subRectHeight > 0)
                camera.pixelRect = new Rect(0f, 0f, subRectWidth, subRectHeight);
            else
                camera.rect = new Rect(0, 0, 1, 1);
            Matrix4x4 leftProj = camera.projectionMatrix;
            beforeRenderProjection[0] = leftProj;
            if (owner.refineEyeView) EyeView.Refine(camera, actualEyes[0].Position, owner.unitsPerMeter);
            Matrix4x4 leftView = camera.worldToCameraMatrix;
            leftPos = eyeTransform.position;
            leftRot = eyeTransform.rotation;
            actualEyes[0] = new RigidPose(Position(leftPos), Rotation(leftRot));

            var leftMask = owner.DesktopSource == SpectatorEye.Left ? null : owner.hiddenArea;
            var rightMask = owner.DesktopSource == SpectatorEye.Right ? null : owner.hiddenArea;

            if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 9);
            SrpSingleContextOutcome outcome;
            if (hd != null)
            {
                outcome = hd.TryRenderSingleContextPair(
                    camera, eyeView, pairPipeline,
                    left, leftPos, leftRot, leftView, leftProj, leftProj,
                    right, rightPos, rightRot, rightView, rightProj, rightProj,
                    frameExecutor, leftMask, rightMask, owner.vrsCamera);
            }
            else if (urp != null)
            {
                outcome = urp.TryRenderSingleContextPair(
                    camera, eyeView, pairPipeline,
                    left, leftProj,
                    right, rightPos, rightRot, rightView, rightProj, rightProj,
                    frameExecutor, leftMask, rightMask, owner.vrsCamera);
            }
            else
            {
                outcome = owner.TryRenderGeneralSrpSingleContextPair(
                    camera, left, right,
                    rightPos, rightRot, rightView, rightProj,
                    leftProj, rightProj,
                    frameExecutor, leftMask, rightMask);
            }

            if (outcome == SrpSingleContextOutcome.NotAttempted || outcome == SrpSingleContextOutcome.NotArmed)
            {
                camera.rect = new Rect(0, 0, 1, 1);
                return false;
            }

            if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 10);
            if (!Current)
            {
                renderedBoth = false;
                return true;
            }
            if (owner.eyeFarClip != null)
            {
                farClip.Verify();
                if (!owner.farClipReported)
                {
                    owner.farClipReported = true;
                    owner.Logger.LogInfo("EYE_FAR_CLIP generation=" + pair.Generation + " frame=" + pair.Number +
                        " beforeUnits=" + Number(farClip.Original) + " eyeUnits=" + Number(farClip.Effective) +
                        " unitsPerMeter=" + Number(owner.unitsPerMeter));
                }
            }
            if (outcome == SrpSingleContextOutcome.CompletedBothEyes)
            {
                camera.rect = new Rect(0, 0, 1, 1);
                owner.ProtectWorld(left);
                owner.ProtectWorld(right);
                if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 14);
                renderedBoth = Current && owner.eyes[0] == left && owner.eyes[1] == right;
                return true;
            }
            if (outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback)
            {
                camera.rect = new Rect(0, 0, 1, 1);
                owner.ProtectWorld(left);
                if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 11);
                renderedBoth = Current && Draw(1, right, frameExecutor) && Current && owner.eyes[1] == right;
                return true;
            }

            camera.rect = new Rect(0, 0, 1, 1);
            renderedBoth = false;
            return true;
        }

        internal StereoFrameExecutor BeginFrame()
        {
            owner.ValidatePipeline();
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

        public bool Draw(int i, RenderTexture target, StereoFrameExecutor frameExecutor)
        {
            if (owner.eyes[i] != target) return false;
            var actualEyes = owner.pairActualEyes;
            var beforeRenderProjection = owner.pairBeforeRenderProjection;
            var eye = optics[i];
            bool canted = Math.Abs(eye.EyeToHead.Rotation.W) < 0.99999999;
            var eyeTransform = camera.transform;
            Vector3 targetPosition = Vector(actualEyes[i].Position);
            eyeTransform.position = targetPosition;
            var requestedRotation = QuaternionValue(actualEyes[i].Rotation);
            eyeTransform.rotation = requestedRotation;
            bool atTranslationLimit = false;
            Vector3? beforeAxis = null, beforeFinish = null;
            if (owner.refineEyePosition) EyePositionRefinement.Apply(eyeTransform, actualEyes[i].Position,
                (float)owner.unitsPerMeter, out atTranslationLimit, out beforeAxis, out beforeFinish);
            restore.RecordOwnedEyePose();
            if (owner.rootEye != null && i == 0 && pairCaptureEnabled)
            {
                string mismatch = owner.rootEye.UnmatchedParent(eyeTransform);
                if (mismatch != null) owner.Logger.LogInfo("ROOT_EYE_SKIPPED parent=" + CameraDiagnostics.Text(mismatch));
            }
            var rootScope = owner.rootEye == null ? null : owner.rootEye.Begin(eyeTransform, targetPosition, requestedRotation, owner.unitsPerMeter);
            using (rootScope)
            {
                if (rootScope != null) atTranslationLimit = false;
                owner.ReapplyMotionTarget(camera);
                camera.ResetWorldToCameraMatrix();
                eyeClip.Apply();
                if (owner.eyeFarClip != null) farClip.Project(eye);
                else camera.projectionMatrix = EyeCameraProjection.Projection(eye, camera.nearClipPlane, camera.farClipPlane, eyeFov);
                if (owner.disableOcclusionCulling) camera.useOcclusionCulling = false;
                camera.targetTexture = target;
                if (subRectActive && subRectWidth > 0 && subRectHeight > 0)
                    camera.pixelRect = new Rect(0f, 0f, subRectWidth, subRectHeight);
                else
                    camera.rect = new Rect(0, 0, 1, 1);
                beforeRenderProjection[i] = camera.projectionMatrix;
                var stableProjection = beforeRenderProjection[i];
                if (owner.refineEyeView) EyeView.Refine(camera, actualEyes[i].Position, owner.unitsPerMeter);
                bool stacked = owner.viewport != null && owner.viewport.Stacked;
                Matrix4x4 stackView = stacked ? camera.worldToCameraMatrix : default(Matrix4x4);
                // Evidence must describe the applied engine transform, including
                // Unity float precision, rather than only the requested math result.
                actualEyes[i] = new RigidPose(Position(eyeTransform.position), Rotation(eyeTransform.rotation));
                if (hierarchy != null) hierarchy[i] = CameraDiagnostics.EyeHierarchy(eyeTransform, atTranslationLimit, beforeAxis, beforeFinish);
                if (overlays != null) overlays.ApplyEye(i);
                bool separateUi = overlays != null && overlays.UiMask != 0;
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
            if (owner.overlaySettings.CopyPanelOnly || owner.overlaySettings.CaptureScreenCameraCanvases)
                owner.RenderPanelRegion(overlays, i, canted, captureAdmission.CaptureBeforeUi && owner.overlaySettings.CaptureUncroppedUi);
            else overlays.RenderUiEye(i);
            if (eyeView != null) eyeView.SliceEye = -1;
            overlays.ValidateLayerExclusive(i == 0 ? "after UI left" : "after UI right");
        }

        void DrawScene(int i, RenderTexture target, StereoFrameExecutor frameExecutor,
            Matrix4x4 stableProjection, bool stacked, bool separateUi)
        {
            // SpectatorOutput blits this very texture, including lens-hidden pixels.
            var mask = owner.DesktopSource == (i == 0 ? SpectatorEye.Left : SpectatorEye.Right) ? null : owner.hiddenArea;
            var features = new StereoDrawFeatures(mask, owner.vrsCamera);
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
            using (var srpEye = frameExecutor.BeginEye(i, camera))
            {
                bool rerenderUnverifiedEye1 = false;
                using (var shadowReuse = owner.builtInShadowReuse == null
                    ? default(BuiltInShadowReuse.EyeLease)
                    : owner.builtInShadowReuse.BeginEye(i, camera))
                {
                    using (features.Begin(camera, target, i, stableProjection))
                    {
                        if (i == 0 && separateUi && captureAdmission.CaptureBeforeUi && owner.captureOpaqueLeft)
                            owner.RenderWithOpaqueCapture(camera, overlays);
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
                    using (features.Begin(camera, target, i, stableProjection))
                    {
                        if (overlays != null) overlays.RenderGameEye(i); else camera.Render();
                    }
                }
                if (owner.singleViewScript != null) script.Verify();
                if (owner.eyeFarClip != null)
                {
                    farClip.Verify();
                    if (i == 1 && !owner.farClipReported)
                    {
                        owner.farClipReported = true;
                        owner.Logger.LogInfo("EYE_FAR_CLIP generation=" + pair.Generation + " frame=" + pair.Number +
                            " beforeUnits=" + Number(farClip.Original) + " eyeUnits=" + Number(farClip.Effective) +
                            " unitsPerMeter=" + Number(owner.unitsPerMeter));
                    }
                }
                if (taa != null) taa.VerifyEye();
                if (srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
                if (owner.outerTaa != null && captureAdmission.CaptureBeforeUi) owner.outerTaa.Observe(i);
            }
        }
    }

    SrpSingleContextOutcome TryRenderGeneralSrpSingleContextPair(
        Camera eye0, RenderTexture leftTarget, RenderTexture rightTarget,
        Vector3 rightPos, Quaternion rightRot, Matrix4x4 rightView, Matrix4x4 rightProj,
        Matrix4x4 leftVrsProj, Matrix4x4 rightVrsProj,
        StereoFrameExecutor frameExecutor, HiddenAreaMeshPass leftMask, HiddenAreaMeshPass rightMask)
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
        if (scGenRenderEye0 == null)
        {
            scGenRenderEye0 = GeneralSingleContextRenderEye0;
            scGenBeforeArmEye0 = GeneralSingleContextBeforeArmEye0;
            scGenOnEye0End = GeneralSingleContextOnEye0End;
            scGenOnEye1Begin = GeneralSingleContextOnEye1Begin;
            scGenOnEye1End = GeneralSingleContextOnEye1End;
        }

        Camera eye1;
        if (!srpSecondaryEye.Prepare(eye0, rightTarget, rightPos, rightRot, rightView, rightProj,
            requireNoPostProcessing: false, disableOcclusionCulling: frameExecutor.DisableOcclusion, out eye1))
            return SrpSingleContextOutcome.NotAttempted;

        scGenEye0 = eye0;
        scGenEye1 = eye1;
        scGenLeftTarget = leftTarget;
        scGenRightTarget = rightTarget;
        scGenLeftHidden = leftMask;
        scGenRightHidden = rightMask;
        scGenLeftVrsProj = leftVrsProj;
        scGenRightVrsProj = rightVrsProj;
        scGenTwoPhase = kind == RenderPipelineKind.HighDefinition;
        scGenActiveHidden = default(HiddenAreaMeshPass.Scope);
        scGenActiveVrs = default(D3D11VrsCamera.Lease);

        try
        {
            object activePipeline = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
            bool useShadows = frameExecutor.UseShadows;
            var outcome = srpSingleContextSession.Execute(
                frameExecutor.Host,
                bridge,
                eye0,
                eye1,
                Time.frameCount,
                useShadows ? QualitySettings.shadowDistance : 0f,
                useShadows ? QualitySettings.shadowCascades : 0,
                useShadows && QualitySettings.shadows != ShadowQuality.Disable,
                frameExecutor.DisableOcclusion,
                scGenRenderEye0,
                null,
                scGenOnEye0End,
                scGenOnEye1Begin,
                scGenOnEye1End,
                scGenBeforeArmEye0);

            bool pipelineIntact = activePipeline == null || UnityPipelineAccess.IsCurrent(activePipeline);
            if (outcome == SrpSingleContextOutcome.CompletedBothEyes)
            {
                if (!pipelineIntact || eye0 == null || eye1 == null || eye1.enabled ||
                    eye0.targetTexture != leftTarget || eye1.targetTexture != rightTarget ||
                    !leftTarget || !rightTarget || !leftTarget.IsCreated() || !rightTarget.IsCreated())
                    return SrpSingleContextOutcome.FailedMidPair;
            }
            else if (outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback)
            {
                if (!pipelineIntact || eye0 == null || eye0.targetTexture != leftTarget ||
                    !leftTarget || !leftTarget.IsCreated())
                    return SrpSingleContextOutcome.FailedMidPair;
            }
            return outcome;
        }
        finally
        {
            try { CloseGeneralSingleContextPeripherals(); } catch { }
            srpSecondaryEye?.ReleaseTarget();
            scGenEye0 = scGenEye1 = null;
            scGenLeftTarget = scGenRightTarget = null;
            scGenLeftHidden = scGenRightHidden = null;
        }
    }

    void GeneralSingleContextRenderEye0() => scGenEye0.Render();

    void GeneralSingleContextBeforeArmEye0()
    {
        if (scGenLeftHidden != null)
            scGenActiveHidden = scGenLeftHidden.Begin(scGenEye0, scGenLeftTarget, 0);
        if (vrsCamera != null)
            scGenActiveVrs = vrsCamera.Begin(scGenEye0, 0, scGenLeftVrsProj,
                ignoredSibling: scGenTwoPhase ? scGenEye1 : null, alreadyBegun: false);
    }

    void GeneralSingleContextOnEye0End() => CloseGeneralSingleContextPeripherals();

    void GeneralSingleContextOnEye1Begin()
    {
        if (scGenRightHidden != null)
            scGenActiveHidden = scGenRightHidden.Begin(scGenEye1, scGenRightTarget, 1);
        if (vrsCamera != null)
            scGenActiveVrs = vrsCamera.Begin(scGenEye1, 1, scGenRightVrsProj,
                ignoredSibling: null, alreadyBegun: scGenTwoPhase);
    }

    void GeneralSingleContextOnEye1End() => CloseGeneralSingleContextPeripherals();

    void CloseGeneralSingleContextPeripherals()
    {
        var v = scGenActiveVrs;
        scGenActiveVrs = default(D3D11VrsCamera.Lease);
        var h = scGenActiveHidden;
        scGenActiveHidden = default(HiddenAreaMeshPass.Scope);
        try { v.Dispose(); }
        finally { h.Dispose(); }
    }
}
