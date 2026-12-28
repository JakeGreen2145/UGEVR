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
        internal Injector owner;
        internal Camera camera;
        internal long selection;
        internal ulong pairGeneration, pairFrame;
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

        public bool Current => owner.callbacks.Running && owner.active && !owner.draining &&
            owner.generation == pairGeneration && owner.frameId == pairFrame && owner.cameras.Valid(selection);

        internal StereoFrameExecutor BeginFrame()
        {
            if (owner.srpStereoReuse != null && !owner.srpStereoReuse.ValidateOrDisposeOnPipelineSwap())
                owner.srpStereoReuse = null;
            var host = owner.srpCoordinator;
            if (host == null || !host.Active) return default;
            bool geometry = host.ShadowBridgeReady || host.CullBridgeReady;
            float near = geometry ? (owner.eyeNearClipLimitMeters > 0 ? eyeClip.EffectiveNear : camera.nearClipPlane) : 0;
            float far = geometry ? (owner.eyeFarClip != null ? farClip.Effective : camera.farClipPlane) : 0;
            return new StereoFrameExecutor(host, camera,
                owner.pairActualEyes[0], geometry ? optics[0].Frustum(near, far) : default,
                owner.pairActualEyes[1], geometry ? optics[1].Frustum(near, far) : default,
                owner.disableOcclusionCulling, requireShadowBridge: true);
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
            if (!Current || owner.eyes[i] != target) return false;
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
                camera.rect = new Rect(0, 0, 1, 1);
                camera.targetTexture = target;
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
                DrawScene(i, target, frameExecutor, stableProjection, stacked, separateUi);
                if (eyeView != null) eyeView.Eye = -1;
                if (!Current) return false;
                if (jitter != null) jitter.Verify();
                if (owner.useEyeCullingMatrix) restore.VerifyEyeCulling();
                if (stacked && owner.universal == null)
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
            var shadows = owner.eyeShadows == null ? null : owner.eyeShadows.Begin(owner.unitsPerMeter, i);
            using (shadows)
            using (taa == null ? default(StereoTaaHistory.Pass) : taa.BeginEye(i, owner.pairBeforeRenderProjection[i]))
            using (owner.eyeHdr == null ? default(EyeHdrOverride.Draw) : owner.eyeHdr.Begin(camera))
            using (var script = owner.singleViewScript == null ? default(SingleViewScript.Draw) : owner.singleViewScript.Begin(camera))
            using (owner.highDefinition != null || mask == null ? default(HiddenAreaMeshPass.Scope) : mask.Begin(camera, target, i,
                owner.universal != null ? HiddenAreaMeshPass.Pipeline.Universal : HiddenAreaMeshPass.Pipeline.BuiltIn))
            using (var srpEye = owner.highDefinition == null ? frameExecutor.BeginEye(i, camera) : default(SrpCoordinatorRuntimeHost.EyeLease))
            {
                using (owner.highDefinition != null || owner.vrsCamera == null ? default(D3D11VrsCamera.Lease) : owner.vrsCamera.Begin(camera, i, stableProjection))
                {
                    if (owner.highDefinition != null) owner.highDefinition.Render(camera, eyeView, pairPipeline, i, frameExecutor, mask, owner.vrsCamera, stableProjection);
                    else if (owner.universal != null && stacked)
                    {
                        var child = owner.viewport.Viewmodel;
                        if (child == null) throw new InvalidOperationException("Selected URP overlay disappeared.");
                        owner.universal.RenderStack(camera, eyeView, pairPipeline, child,
                            EyeCameraProjection.Projection(optics[i], child.nearClipPlane, child.farClipPlane));
                    }
                    else if (owner.universal != null) owner.universal.Render(camera, eyeView, pairPipeline);
                    else if (i == 0 && separateUi && captureAdmission.CaptureBeforeUi && owner.captureOpaqueLeft)
                        owner.RenderWithOpaqueCapture(camera, overlays);
                    else if (overlays != null) overlays.RenderGameEye(i); else camera.Render();
                }
                if (owner.singleViewScript != null) script.Verify();
                if (owner.eyeFarClip != null)
                {
                    farClip.Verify();
                    if (i == 1 && !owner.farClipReported)
                    {
                        owner.farClipReported = true;
                        owner.Logger.LogInfo("EYE_FAR_CLIP generation=" + pairGeneration + " frame=" + pairFrame +
                            " beforeUnits=" + Number(farClip.Original) + " eyeUnits=" + Number(farClip.Effective) +
                            " unitsPerMeter=" + Number(owner.unitsPerMeter));
                    }
                }
                if (taa != null) taa.VerifyEye();
                if (srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
                if (owner.outerTaa != null && captureAdmission.CaptureBeforeUi) owner.outerTaa.Observe(i);
            }
            if (measurePair) GL.IssuePluginEvent(owner.timingEvent, 10 + 3 * i);
            if (shadows != null && shadows.Overridden)
                owner.Logger.LogWarning("Game changed shadow distance during eye rendering. Leaving game settings in control.");
            if (captureAdmission.CaptureBeforeUi)
                owner.Logger.LogInfo("EYE_SHADOW eye=" + i + " applied=" + (shadows == null ? "unchanged" : shadows.Applied.ToString(CultureInfo.InvariantCulture)) +
                    " after=" + QualitySettings.shadowDistance.ToString(CultureInfo.InvariantCulture));
        }
    }
}
