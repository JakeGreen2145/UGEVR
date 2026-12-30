using System;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;
using Valve.VR;

public partial class Injector
{
    static readonly uint editorStateSize = (uint)Marshal.SizeOf(typeof(VRControllerState_t));
    readonly InWorldGizmo editorGizmo = new InWorldGizmo();
    AuthoringBrowser editorBrowser;
    InWorldPicker editorPicker;
    GameObject[] editorRoots;
    GameObject[] editorProtection;
    Camera editorCamera;
    Scene editorScene;
    AuthoringHandle editorSelection;
    readonly StoredVisualAttachment.EditorMount editorMount = new StoredVisualAttachment.EditorMount();
    InWorldAnchor editorAnchor;
    InWorldTool editorTool;
    bool editorArmed, editorGrip, editorTrigger;
    TrackingOrigin editorOrigin;
    ActionPair editorActions;
    bool editorActionsReady;
    uint editorHand = uint.MaxValue;
    double editorLastSample;
    int editorRefreshFrame;
    bool editorScopeTooLarge;
    string editorStatus;
    LineRenderer[] editorLines;
    Material editorLineMaterial;

    bool ApplyInWorldEditorCommand(string operation, out string detail)
    {
        detail = "Enable the editor with editor-enable.";
        switch (operation)
        {
            case "editor-enable":
#if UGEVR_UNITY52
                detail = "The editor requires Unity 5.3 scene ownership.";
                return false;
#else
                if (openXRRequested ? openXR == null ||
                    (liveXr == null && xrMenuRoute == null && openXR.ActionRoute == null) : system == null)
                {
                    detail = "The editor requires a runtime with tracked controller actions.";
                    return false;
                }
                if (editorBrowser == null)
                {
                    editorBrowser = new AuthoringBrowser(Thread.CurrentThread, true);
                    editorProtection = new GameObject[2];
                    editorPicker = new InWorldPicker(editorProtection);
                    editorStatus = "Waiting for tracked controller";
                }
                break;
#endif
            case "editor-clear-pins":
                agentPins.Items.Clear();
                break;
            case "editor-pin":
            case "editor-unpin":
                var selected = AgentSelected;
                if (selected == null) { detail = "No selected object."; return false; }
                PruneAgentPins();
                if (operation == "editor-unpin") agentPins.Items.Remove(selected);
                else if (!agentPins.Pin(selected)) { detail = "Pin limit reached (16)."; return false; }
                break;
            case "editor-disable":
                StopInWorldEditor();
                break;
            case "editor-status":
                break;
            default:
                if (editorBrowser == null) return false;
                CancelInWorldGrab();
                switch (operation)
                {
                    case "editor-cancel": break;
                    case "editor-world": editorAnchor = InWorldAnchor.World; break;
                    case "editor-left": editorAnchor = InWorldAnchor.LeftHand; break;
                    case "editor-right": editorAnchor = InWorldAnchor.RightHand; break;
                    case "editor-head": editorAnchor = InWorldAnchor.Head; break;
                    case "editor-translate": editorTool = InWorldTool.Translate; break;
                    case "editor-rotate": editorTool = InWorldTool.Rotate; break;
                    case "editor-scale": editorTool = InWorldTool.Scale; break;
                    default: return false;
                }
                break;
        }

        detail = editorBrowser == null ? "Editor disabled" :
            editorStatus + " | Anchor " + editorAnchor + " | Tool " + editorTool +
            " | " + (editorGizmo.Grabbing ? "grabbing" : "idle") +
            (editorSelection == null ? "" : " | Selected " + EditorSelectorText(editorSelection)) +
            (editorMount.Target == null ? "" : " | Mounted " + editorMount.Offset.Anchor + " " +
                EditorSelectorText(editorMount.Target));
        return true;
    }

    static string EditorSelectorText(AuthoringHandle handle)
    {
        var selector = handle.Selector;
        var text = selector.SceneName + " / " + string.Join(" / ", selector.Path);
        return text.Length <= 720 ? text : text.Substring(0, 717) + "...";
    }

    void CancelInWorldGrab()
    {
        editorGizmo.Cancel();
        editorArmed = editorGrip = editorTrigger = false;
        editorStatus = "Ready";
    }

    void StopInWorldEditor()
    {
        CancelInWorldGrab();
        if (editorBrowser != null) agentDirty = true;
        editorBrowser = null;
        editorPicker = null;
        editorCamera = null;
        editorRoots = editorProtection = null;
        editorSelection = null;
        editorMount.Clear();
        agentPick = false;
        editorHand = uint.MaxValue;
        editorLastSample = 0;
        if (editorLines != null)
        {
            foreach (var line in editorLines)
            {
                if (line == null) continue;
                line.enabled = false;
                Destroy(line.gameObject);
            }
        }
        if (editorLineMaterial != null) Destroy(editorLineMaterial);
        editorLines = null;
        editorLineMaterial = null;
    }

    bool EditorHandPose(ETrackedControllerRole role, RigidPose trackingAnchor, out uint index, out RigidPose pose,
        bool pointer = false)
    {
        if (openXRRequested)
        {
            index = role == ETrackedControllerRole.LeftHand ? 0u : 1u;
            var hand = index == 0 ? editorActions.Left : editorActions.Right;
            var samplePose = pointer ? hand.Aim : hand.Grip;
            pose = default(RigidPose);
            if (!editorActionsReady || !AgentHand.TryPose(samplePose, out pose)) return false;
            pose = TrackingMath.ComposeEye(trackingAnchor, pose, new RigidPose(default(Position), Orientation.Identity),
                editorOrigin, unitsPerMeter, retainGameTilt);
            return true;
        }
        index = system.GetTrackedDeviceIndexForControllerRole(role);
        pose = default(RigidPose);
        if (index >= poses.Length) return false;
        var sample = poses[index];
        if (!sample.bDeviceIsConnected || !sample.bPoseIsValid || sample.eTrackingResult != ETrackingResult.Running_OK)
            return false;
        pose = TrackingMath.ComposeEye(trackingAnchor, StereoOptics.Pose(sample.mDeviceToAbsoluteTracking),
            new RigidPose(default(Position), Orientation.Identity), origin, unitsPerMeter, retainGameTilt);
        return true;
    }

    bool TryEditorAnchor(InWorldAnchor mount, RigidPose trackingAnchor, RigidPose head, out RigidPose pose)
    {
        switch (mount)
        {
            case InWorldAnchor.Head:
                pose = TrackingMath.ComposeEye(trackingAnchor, head, new RigidPose(default(Position), Orientation.Identity),
                    editorOrigin, unitsPerMeter, retainGameTilt);
                return true;
            case InWorldAnchor.LeftHand:
            case InWorldAnchor.RightHand:
                uint unused;
                return EditorHandPose(mount == InWorldAnchor.LeftHand ? ETrackedControllerRole.LeftHand :
                    ETrackedControllerRole.RightHand, trackingAnchor, out unused, out pose);
            default:
                pose = new RigidPose(default(Position), Orientation.Identity);
                return true;
        }
    }

    InWorldRenderScope BeginInWorldEditor(Camera camera, RigidPose trackingAnchor, RigidPose head, bool captureHud,
        TrackingOrigin calibration = null)
    {
        if (editorBrowser == null) return default(InWorldRenderScope);
        editorOrigin = calibration ?? origin;
        var preview = default(VisualAttachment.EditorPreview);
        try
        {
            if (!Application.isFocused || (openXRRequested ? !editorActionsReady : !system.IsInputAvailable()) ||
                panelReader != null || localMenus != 0 || motionMenu)
            {
                CancelInWorldGrab();
                editorStatus = "Waiting for focus";
                return default(InWorldRenderScope);
            }

            var scene = SceneManager.GetActiveScene();
            if (editorCamera != camera || editorScene != scene)
            {
                CancelInWorldGrab();
                if (editorSelection != null) agentDirty = true;
                editorSelection = null;
                editorMount.Clear();
                editorCamera = camera;
                editorScene = scene;
                editorRoots = null;
            }
            editorProtection[0] = camera.transform.root.gameObject;
            editorProtection[1] = transform.root.gameObject;
            if (sessionAuthoringRoots != null)
            {
                editorRoots = sessionAuthoringRoots();
                editorScopeTooLarge = false;
            }
            else if (editorRoots == null || Time.frameCount - editorRefreshFrame >= 60)
            {
                editorScopeTooLarge = scene.rootCount > InWorldPicker.MaxRoots;
                editorRoots = editorScopeTooLarge ? new GameObject[0] : scene.GetRootGameObjects();
                editorRefreshFrame = Time.frameCount;
            }

            RigidPose grip, anchor;
            uint hand;
            var role = editorAnchor == InWorldAnchor.RightHand ? ETrackedControllerRole.LeftHand : ETrackedControllerRole.RightHand;
            VRControllerState_t state = default(VRControllerState_t);
            if (!EditorHandPose(role, trackingAnchor, out hand, out grip, true) ||
                (!openXRRequested && !system.GetControllerState(hand, ref state, editorStateSize)) ||
                !TryEditorAnchor(editorAnchor, trackingAnchor, head, out anchor))
            {
                CancelInWorldGrab();
                editorStatus = "Waiting for tracked controller or anchor";
                return default(InWorldRenderScope);
            }
            double now = InputClock();
            if (hand != editorHand || now - editorLastSample > .2)
            {
                CancelInWorldGrab();
                editorHand = hand;
            }
            editorLastSample = now;

            const ulong gripButton = 1UL << (int)EVRButtonId.k_EButton_Grip;
            const ulong cancelButton = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
            var action = hand == 0 ? editorActions.Left : editorActions.Right;
            float squeeze = openXRRequested ? action.Squeeze : state.rAxis2.x;
            float trigger = openXRRequested ? action.Trigger : state.rAxis1.x;
            bool cancel = openXRRequested ? action.Primary != 0 : (state.ulButtonPressed & cancelButton) != 0;
            if (float.IsNaN(squeeze) || float.IsInfinity(squeeze) || float.IsNaN(trigger) || float.IsInfinity(trigger))
            {
                CancelInWorldGrab();
                editorStatus = "Waiting for valid grip input";
                return default(InWorldRenderScope);
            }
            bool pressed = (state.ulButtonPressed & gripButton) != 0 || squeeze > (editorGrip ? .4f : .6f);
            bool clicked = (state.ulButtonPressed & (1UL << (int)EVRButtonId.k_EButton_Axis1)) != 0 ||
                trigger > (editorTrigger ? .4f : .6f);
            preview = PreviewEditorMount(trackingAnchor, head);
            GameObject hit;
            float distance;
            RigidPose viewer;
            TryEditorAnchor(InWorldAnchor.Head, trackingAnchor, head, out viewer);
            double margin = Math.Min((camera.farClipPlane - camera.nearClipPlane) * .1, Math.Max(.0001, unitsPerMeter * .01));
            double screenMeters = captureHud ? overlaySettings.OverlayPlaneMeters : 1.5;
            float screenDistance = (float)Math.Max(camera.nearClipPlane + margin,
                Math.Min(camera.farClipPlane - margin, screenMeters * unitsPerMeter));
            float screenWidth = captureHud ? (float)(overlaySettings.OverlayWidthMeters * unitsPerMeter) : 0;
            var status = editorPicker.Pick(editorRoots, grip, camera, viewer, screenDistance,
                (float)(12 * unitsPerMeter), out hit, out distance, screenWidth);
            if (editorScopeTooLarge) status = AuthoringStatus.LimitExceeded;
            if (cancel) CancelInWorldGrab();
            else if ((agentPick || (clicked && !editorTrigger && editorArmed)) && !pressed && !editorGizmo.Grabbing &&
                status == AuthoringStatus.Unique)
            {
                var selection = editorPicker.Select(editorBrowser, editorRoots, hit, out editorSelection);
                agentDirty = true;
                PruneAgentPins();
                editorStatus = selection != AuthoringStatus.Unique ? selection.ToString() :
                    agentPins.Pin(hit) ? "Selected and pinned" : "Selected (pin limit reached)";
            }
            else if (!pressed && !clicked) editorArmed = true;
            else if (pressed && editorArmed && !editorGrip && status == AuthoringStatus.Unique)
            {
                var selection = editorPicker.Select(editorBrowser, editorRoots, hit, out editorSelection);
                agentDirty = true;
                editorStatus = selection.ToString();
                if (selection == AuthoringStatus.Unique)
                {
                    if (VisualAttachment.CanPreviewEditor(hit))
                    {
                        var target = hit.transform;
                        var canvas = hit.GetComponent<Canvas>();
                        var pose = new RigidPose(Position(target.position), Rotation(target.rotation));
                        double scale = 1;
                        RigidPose oldAnchor;
                        if (preview.Applied && ReferenceEquals(editorMount.Target.Target, hit) &&
                            TryEditorAnchor(editorMount.Offset.Anchor, trackingAnchor, head, out oldAnchor))
                        {
                            var old = editorMount.Offset;
                            pose = new RigidPose(oldAnchor.Position + oldAnchor.Rotation.Rotate(old.Pose.Position),
                                oldAnchor.Rotation * old.Pose.Rotation);
                            scale = old.Scale;
                        }
                        else if (canvas != null && canvas.renderMode != RenderMode.WorldSpace)
                        {
                            var panel = (RectTransform)target;
                            scale = captureHud ? overlaySettings.OverlayWidthMeters : 1;
                            pose = OverlayPanelGeometry.Place(viewer, screenDistance, scale * unitsPerMeter,
                                panel.rect.width / panel.rect.height, panel.pivot.x, panel.pivot.y);
                        }
                        editorGizmo.Begin(new StoredVisualAttachment.EditorOffset(editorAnchor,
                            InWorldGizmo.Relative(anchor, pose), scale), anchor, grip);
                        editorStatus = "Ready";
                    }
                    else editorStatus = "Selected; transform preview unavailable for this object";
                }
            }
            else if (!editorGizmo.Grabbing && status != AuthoringStatus.Unique && !pressed)
                editorStatus = status.ToString();

            agentPick = false;
            editorGrip = pressed;
            editorTrigger = clicked;
            if (editorGizmo.Grabbing)
            {
                // A committed attachment can be picked at its rendered pose.
                // End that borrow before computing a new scope on the same target.
                var previous = preview;
                preview = default(VisualAttachment.EditorPreview);
                previous.Dispose();
                editorGizmo.Update(editorTool, anchor, grip, unitsPerMeter);
                var target = (GameObject)editorSelection.Target;
                if (target == null || editorPicker.Protected(target.transform, true))
                    CancelInWorldGrab();
                else
                    preview = VisualAttachment.PreviewEditor(editorBrowser, editorRoots, editorSelection,
                        anchor, editorGizmo.Preview, (float)unitsPerMeter);
                if (!preview.Applied)
                {
                    CancelInWorldGrab();
                    editorStatus = "Selection changed or is no longer mountable";
                }
                else if (!pressed)
                {
                    editorGizmo.Commit(editorMount, editorSelection);
                    agentDirty = true;
                    editorStatus = "Committed in this session";
                }
            }

            if (!preview.Applied) preview = PreviewEditorMount(trackingAnchor, head);

            var gizmoTarget = editorGizmo.Grabbing ? editorSelection : editorMount.Target;
            DrawInWorldLines(camera, grip, distance, status == AuthoringStatus.Unique,
                preview.Applied ? ((GameObject)gizmoTarget.Target).transform : null);
            return new InWorldRenderScope(preview, editorLines);
        }
        catch (Exception error)
        {
            try { preview.Dispose(); }
            finally { StopInWorldEditor(); }
            if (error is VisualRestorationException) throw;
            Logger.LogWarning("In-world editor disabled: " + error.Message);
            return default(InWorldRenderScope);
        }
    }

    VisualAttachment.EditorPreview PreviewEditorMount(RigidPose trackingAnchor, RigidPose head)
    {
        if (editorMount.Target == null) return default(VisualAttachment.EditorPreview);
        var obj = (GameObject)editorMount.Target.Target;
        if (obj == null || editorPicker.Protected(obj.transform, true))
        {
            editorMount.Clear();
            return default(VisualAttachment.EditorPreview);
        }
        RigidPose anchor;
        if (!TryEditorAnchor(editorMount.Offset.Anchor, trackingAnchor, head, out anchor))
            return default(VisualAttachment.EditorPreview);
        var preview = VisualAttachment.PreviewEditor(editorBrowser, editorRoots, editorMount.Target,
            anchor, editorMount.Offset, (float)unitsPerMeter);
        if (!preview.Applied) editorMount.Clear();
        return preview;
    }

    void DrawInWorldLines(Camera camera, RigidPose grip, float distance, bool hit, Transform target)
    {
        if (editorLines == null)
        {
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return;
            editorLineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            editorLines = new LineRenderer[4];
            for (int i = 0; i < editorLines.Length; ++i)
            {
                var owner = new GameObject(i == 0 ? "UGEVR authoring laser" : "UGEVR authoring axis");
                owner.hideFlags = HideFlags.HideAndDontSave;
                owner.transform.SetParent(transform, false);
                var line = editorLines[i] = owner.AddComponent<LineRenderer>();
                line.enabled = false;
                line.sharedMaterial = editorLineMaterial;
                line.useWorldSpace = true;
                line.positionCount = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
            }
        }
        // Use the first layer actually rendered by the selected game camera.
        for (int layer = 0; layer < 32; ++layer)
        {
            if ((camera.cullingMask & (1 << layer)) == 0) continue;
            foreach (var line in editorLines) line.gameObject.layer = layer;
            break;
        }
        SetEditorLine(editorLines[0], Vector(grip.Position),
            Vector(grip.Position + grip.Rotation.Rotate(new Position(0, 0, distance))),
            hit ? new Color(1f, .64f, .41f) : new Color(.45f, .65f, .85f));
        if (target == null) return;
        var pivot = target.position;
        var length = (float)(unitsPerMeter * .15);
        SetEditorLine(editorLines[1], pivot, pivot + target.right * length, new Color(1f, .35f, .35f));
        SetEditorLine(editorLines[2], pivot, pivot + target.up * length, new Color(.45f, 1f, .55f));
        SetEditorLine(editorLines[3], pivot, pivot + target.forward * length, new Color(.35f, .65f, 1f));
    }

    void SetEditorLine(LineRenderer line, Vector3 start, Vector3 end, Color color)
    {
        LineStyle.Width(line, (float)(unitsPerMeter * .003));
        LineStyle.Color(line, color);
        line.SetPosition(0, start);
        line.SetPosition(1, end);
        line.enabled = true;
    }

    struct InWorldRenderScope : IDisposable
    {
        readonly VisualAttachment.EditorPreview preview;
        readonly LineRenderer[] lines;

        internal InWorldRenderScope(VisualAttachment.EditorPreview preview, LineRenderer[] lines)
        {
            this.preview = preview;
            this.lines = lines;
        }

        public void Dispose()
        {
            try
            {
                if (lines != null)
                    foreach (var line in lines)
                        if (line != null) line.enabled = false;
            }
            finally { preview.Dispose(); }
        }
    }
}
