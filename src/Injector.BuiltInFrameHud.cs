using System;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    BuiltInFrameHud builtInFrameHud;

    bool BuiltInFrameHudEligible() =>
        builtInFrameHud != null &&
        (quickHudPlacement ?? overlayPlacement)?.Fixed != true &&
        overlayOpacity == 1f;

    // Built-in RP compositor overlay HUD for Steam Frame standalone.
    // Captures active ScreenSpaceOverlay canvases once every N frames into a single
    // RenderTexture via OverlayCanvasScope (DepthSlice) and hands it to SteamVR's
    // OpenVR overlay compositor. Non-redraw frames skip OverlayCanvasScope inventory,
    // RectTransform snapshot/restore, and both per-eye UI passes completely while
    // keeping 72 Hz head-tracked HUD reprojection and crisp resolution-independent text.
    sealed class BuiltInFrameHud : IDisposable
    {
        readonly Injector owner;
        readonly CVROverlay overlay;
        readonly int interval;
        Camera hudCamera;
        GameObject hudCameraObject;
        RenderTexture hud;
        IntPtr hudPtr;
        ulong handle;
        int lastCheckedFrame = -1;
        int drawn = -1;
        int presented = -1;
        bool visible;
        bool loggedReady;
        float appliedPlaneMeters = -1f;
        float appliedWidthMeters = -1f;

        public BuiltInFrameHud(Injector owner, int interval = 6)
        {
            this.owner = owner;
            this.interval = HdrpStereoCapability.ClampHudInterval(interval);
            overlay = OpenVR.Overlay;
            if (overlay == null) throw new InvalidOperationException("OpenVR overlays unavailable.");
        }

        public bool IsDue(int currentFrame)
        {
            if (lastCheckedFrame < 0) return true;
            return unchecked(currentFrame - lastCheckedFrame) >= interval;
        }

        public void CaptureAndPresent(Camera sceneCamera)
        {
            if (sceneCamera == null || !owner.active || owner.draining || owner.quitting || owner.tracking.Paused)
            {
                Hide();
                return;
            }
            int currentFrame = Time.frameCount;
            if (!IsDue(currentFrame))
            {
                // Still present any pending capture if a previous pair was skipped.
                PresentIfReady(currentFrame);
                return;
            }
            lastCheckedFrame = currentFrame;

            using (var rectBuffer = owner.overlayRects.Begin())
            {
                OverlayCanvasScope overlays = null;
                try
                {
                    overlays = new OverlayCanvasScope(
                        sceneCamera,
                        owner.unitsPerMeter,
                        owner.overlaySettings.OverlayPlaneMeters,
                        owner.overlaySettings.IncludeOverlayLayers,
                        owner.overlaySettings.OverlayWidthMeters,
                        captureLayoutInputs: false,
                        layoutInputRootRectIds: null,
                        captureNativeUiState: false,
                        nativeUiRendererLimit: NativeUiStateDiagnostics.DefaultRendererLimit,
                        panelClipping: owner.overlaySettings.PanelClipping,
                        clipFactory: null,
                        captureUiGraphicDetails: false,
                        buffer: rectBuffer,
                        depthSliceOnly: true,
                        screenCameraCanvases: false);

                    if (overlays.SelectedCount == 0)
                    {
                        Hide();
                        return;
                    }

                    EnsureTarget(out int w, out int h);
                    EnsureCamera();
                    overlays.SetCommonHead(new RigidPose(Position(Vector3.zero), Rotation(Quaternion.identity)));
                    overlays.UseDepthSlice(hudCamera);
                    overlays.PrepareForPair();

                    double aspect = (double)w / h;
                    double widthUnits = owner.overlaySettings.OverlayWidthMeters * owner.unitsPerMeter;
                    double heightUnits = widthUnits / aspect;
                    float vfov = (float)(2.0 * Math.Atan((heightUnits * 0.5) / overlays.PlaneDistance) * (180.0 / Math.PI));
                    float sliceZ = (float)(overlays.PlaneDistance * OverlayPanelGeometry.SliceScale);

                    // OverlayCanvasScope with depthSliceOnly=true places the panel at
                    // SlicePoint(head, panel, PlaneDistance) = (0, 0, -4*PlaneDistance + PlaneDistance*SliceScale).
                    // Place the HUD camera at the matching SlicePoint origin (0, 0, -4*PlaneDistance).
                    hudCamera.transform.position = new Vector3(0f, 0f, -4f * overlays.PlaneDistance);
                    hudCamera.transform.rotation = Quaternion.identity;
                    hudCamera.clearFlags = CameraClearFlags.SolidColor;
                    hudCamera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                    hudCamera.cullingMask = overlays.UiMask;
                    hudCamera.allowHDR = false;
#if UGEVR_UNITY55
                    Unity55.RequireSingleSample(hud);
#else
                    hudCamera.allowMSAA = false;
#endif
                    hudCamera.depthTextureMode = DepthTextureMode.None;
                    hudCamera.useOcclusionCulling = false;
                    hudCamera.orthographic = false;
                    hudCamera.aspect = (float)aspect;
                    hudCamera.fieldOfView = vfov;
                    hudCamera.nearClipPlane = Math.Max(0.001f, sliceZ * 0.25f);
                    hudCamera.farClipPlane = Math.Max(hudCamera.nearClipPlane + 0.1f, sliceZ * 4.0f);
                    hudCamera.ResetProjectionMatrix();
                    hudCamera.ResetWorldToCameraMatrix();
                    hudCamera.rect = new Rect(0f, 0f, 1f, 1f);
                    hudCamera.targetTexture = hud;
                    hudCamera.Render();
                    overlays.ValidateInactiveCanvases("after Built-in Frame HUD render");
                    drawn = currentFrame;

                    if (!loggedReady)
                    {
                        loggedReady = true;
                        owner.Logger.LogInfo("BUILTIN_FRAME_HUD active " + w + "x" + h +
                            " interval=" + interval + " roots=" + overlays.SelectedCount +
                            " camera=" + sceneCamera.name);
                    }
                }
                catch
                {
                    Hide();
                    throw;
                }
                finally
                {
                    if (hudCamera != null) hudCamera.targetTexture = null;
                    if (overlays != null)
                    {
                        overlays.Dispose();
                        overlays.RebuildRestoredGeometry();
                        try { overlays.ValidateInactiveCanvases("after desktop restoration"); }
                        catch (InvalidOperationException inactiveError) { owner.Logger.LogError(inactiveError.Message); }
                    }
                }
                if (overlays != null && overlays.RestorationConflicts > 0)
                {
                    Hide();
                    owner.Logger.LogError("UI_RESTORATION_CONFLICT " + overlays.RestorationError);
                    if (owner.session != null) owner.session.LastError = "UI restoration conflict: " + overlays.RestorationError;
                    throw new InvalidOperationException("UI state could not be fully restored: " + overlays.RestorationError);
                }
            }
            PresentIfReady(currentFrame);
        }

        void EnsureCamera()
        {
            if (hudCamera != null) return;
            hudCameraObject = new GameObject("UGEVR Built-in Frame HUD camera");
            hudCameraObject.hideFlags = HideFlags.HideAndDontSave;
            hudCamera = hudCameraObject.AddComponent<Camera>();
            hudCamera.enabled = false;
        }

        void EnsureTarget(out int w, out int h)
        {
            int sw = Screen.width > 0 ? Screen.width : 1280;
            int sh = Screen.height > 0 ? Screen.height : 720;
            // Cap compositor HUD resolution at 1280x720 (preserving desktop aspect)
            // for crisp text with minimal Adreno 750 fillrate cost.
            double scale = Math.Min(1.0, Math.Min(1280.0 / sw, 720.0 / sh));
            w = Math.Max(64, (int)Math.Round(sw * scale));
            h = Math.Max(64, (int)Math.Round(sh * scale));
            if (hud != null && hud.IsCreated() && hud.width == w && hud.height == h && hudPtr != IntPtr.Zero)
                return;

            DropTexture();
            hud = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            if (!hud.Create()) throw new InvalidOperationException("Cannot allocate Built-in Frame HUD.");
            hudPtr = hud.GetNativeTexturePtr();
            if (hudPtr == IntPtr.Zero) throw new InvalidOperationException("Built-in Frame HUD texture unavailable.");
        }

        static void Check(EVROverlayError result)
        {
            if (result != EVROverlayError.None) throw new InvalidOperationException("Built-in Frame HUD: " + result);
        }

        void PresentIfReady(int currentFrame)
        {
            if (hud == null || hudPtr == IntPtr.Zero) { Hide(); return; }
            bool shouldPresent = HdrpStereoCapability.ShouldPresentHudUpdate(
                currentFrame, drawn, presented, interval, visible, out bool shouldHide);
            if (shouldHide) { Hide(); return; }
            if (!shouldPresent && !visible) return;

            float planeMeters = (float)owner.overlaySettings.OverlayPlaneMeters;
            float widthMeters = (float)owner.overlaySettings.OverlayWidthMeters;
            if (handle == 0)
            {
                Check(overlay.CreateOverlay("ugevr.frame.builtin.hud." + Guid.NewGuid().ToString("N"), "UGEVR HUD", ref handle));
                // Built-in Camera.Render targets D3D11 bottom-up relative to OpenVR overlay UVs.
                var bounds = new VRTextureBounds_t { uMin = 0, uMax = 1, vMin = 1, vMax = 0 };
                Check(overlay.SetOverlayTextureBounds(handle, ref bounds));
                Check(overlay.SetOverlayFlag(handle, VROverlayFlags.IsPremultiplied, true));
                appliedPlaneMeters = -1f;
                appliedWidthMeters = -1f;
            }
            if (appliedPlaneMeters != planeMeters)
            {
                var m = new HmdMatrix34_t { m0 = 1, m5 = 1, m10 = 1, m11 = -planeMeters };
                Check(overlay.SetOverlayTransformTrackedDeviceRelative(handle, 0, ref m));
                appliedPlaneMeters = planeMeters;
            }
            if (appliedWidthMeters != widthMeters)
            {
                Check(overlay.SetOverlayWidthInMeters(handle, widthMeters));
                appliedWidthMeters = widthMeters;
            }
            if (!shouldPresent) return;
            if (!visible)
            {
                var texture = new Texture_t { handle = hudPtr, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Gamma };
                Check(overlay.SetOverlayTexture(handle, ref texture));
                Check(overlay.ShowOverlay(handle));
                visible = true;
                presented = drawn;
            }
            else
            {
                int nativeErr = GetLastHudOverlayError();
                if (nativeErr != 0) Check((EVROverlayError)nativeErr);
                SetHudOverlayTexture(handle, hudPtr);
                presented = drawn;
            }
        }

        public void Hide()
        {
            SetHudOverlayTexture(0, IntPtr.Zero);
            if (visible && handle != 0) overlay.HideOverlay(handle);
            visible = false;
            drawn = -1;
            presented = -1;
            lastCheckedFrame = -1;
        }

        void DropTexture()
        {
            Hide();
            if (handle != 0) overlay.ClearOverlayTexture(handle);
            if (hud != null) UnityEngine.Object.Destroy(hud);
            hud = null;
            hudPtr = IntPtr.Zero;
        }

        public void Dispose()
        {
            DropTexture();
            if (handle != 0)
            {
                try { overlay.DestroyOverlay(handle); } catch { }
                handle = 0;
            }
            if (hudCameraObject != null)
            {
                try { UnityEngine.Object.Destroy(hudCameraObject); } catch { }
                hudCameraObject = null;
                hudCamera = null;
            }
        }
    }
}
