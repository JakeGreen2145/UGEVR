using System;
using System.Collections.Generic;
using System.IO;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;
using Valve.VR;

namespace Ugevr
{
    internal sealed partial class OpenXRBuiltInOwner
    {
        internal RenderTexture AgentLeft { get { return left; } }
        internal RenderTexture AgentRight { get { return right; } }
        internal RigidPose AgentHead { get; private set; }
        internal int AgentWidth { get { return eyes.ActiveSubRectWidth; } }
        internal int AgentHeight { get { return eyes.ActiveSubRectHeight; } }

        partial void BeginAgentEditor(OpenXRStereo pair, ref IDisposable scope, ref bool capturedActions)
        {
            AgentHead = pair.Head;
            if (MotionOwner == null || !MotionOwner.AgentEditing) return;
            if (ActionRoute != null)
            {
                // One mailbox read, shared with the normal post-render commit.
                CaptureActions(pair.Id);
                capturedActions = true;
            }
            OpenXRD3D11Host.Status state;
            bool focused = scheduler.Read(out state) && state.SessionState == 5;
            scope = MotionOwner.BeginXrEditor(selection.Current, eyes.MotionAnchor, origin, pair, focused);
        }
    }
}

public partial class Injector
{
    readonly AgentPins<GameObject> agentPins = new AgentPins<GameObject>();
    AgentJson agentCapture, agentRecording;
    AgentEyeRecorder agentRecorder;
    RigidPose agentHead;
    bool agentDirty, agentPick;
    double agentUntil, nextAgentSnapshot;
    internal bool AgentEditing { get { return editorBrowser != null; } }
    GameObject AgentSelected { get { return editorSelection == null ? null : editorSelection.Target as GameObject; } }
    GameObject AgentMounted { get { return editorMount.Target == null ? null : editorMount.Target.Target as GameObject; } }
    Camera AgentCamera { get { return openXR != null ? openXR.SubmittedCamera : cameras == null ? null : cameras.Current; } }

    partial void StartAgentXr()
    {
        if (frameOpenXr == null) return;
        // Action sets can only be attached before the first native tick.
        if (!pairedActions && liveXr == null && xrMenuRoute == null)
        {
            try { xrMenuRoute = new OpenXrMotionRoute(openXR.MotionToken, false); }
            catch (Exception ex) { Logger.LogWarning("OpenXR editor actions unavailable. " + ex.Message); }
        }
        openXR.MotionOwner = this;
    }

    internal IDisposable BeginXrEditor(Camera camera, RigidPose? anchor, TrackingOrigin calibration,
        OpenXRStereo pair, bool focused)
    {
        editorActions = xrActions;
        editorActionsReady = focused && (openXR.ActionRoute == null ? xrActionsAvailable :
            openXR.ActionRoute.TryReadLatestSnapshot(out editorActions)) &&
            editorActions.Generation == pair.Id.Generation && editorActions.Number == pair.Id.Number &&
            editorActions.DisplayTime == pair.Id.DisplayTime;
        if (xrActionsChanged) CancelInWorldGrab();
        return BeginInWorldEditor(camera, anchor ?? CameraAnchor(camera), pair.Head,
            overlaySettings.CaptureScreenCameraCanvases, calibration);
    }

#if UGEVR_MONO_D3D12
    IDisposable BeginEditor12(Camera camera, RigidPose head)
    {
        if (!AgentEditing) return null;
        if (compositor.GetLastPoses(poses, gamePoses) != EVRCompositorError.None)
        {
            CancelInWorldGrab();
            return null;
        }
        return BeginInWorldEditor(camera, CameraAnchor(camera), head, false);
    }
#endif

    void PruneAgentPins()
    {
        for (int i = agentPins.Items.Count - 1; i >= 0; --i)
        {
            var obj = agentPins.Items[i];
            if (obj == null || !obj.scene.isLoaded) agentPins.Items.RemoveAt(i);
        }
        if (editorSelection != null && AgentSelected == null) editorSelection = null;
    }

    static bool IsAgentCommand(string operation)
    {
        return operation != null && (operation.StartsWith("editor-", StringComparison.Ordinal) ||
            operation == "context-snapshot" || operation == "scene-query" || operation == "capture-eyes" ||
            operation == "record-start" || operation == "record-stop");
    }

    void AcknowledgeAgentCommand(InjectorSession reporter, SessionCommand command)
    {
        bool ok = false;
        string detail = "Unsupported agent operation.";
        try
        {
            if (!reporter.IsPendingRevision(command.Revision)) return;
            if (AgentRunning() && IsAgentCommand(command.Extension))
                ok = ApplyAgentCommand(command.Extension, reporter, out detail);
        }
        catch (Exception ex) { detail = ex.Message; }
        reporter.AcknowledgeExtension(command, ok, detail);
    }

    bool ApplyAgentCommand(string operation, InjectorSession reporter, out string detail)
    {
        double now = InputClock();
        agentUntil = now + 30;
        detail = operation;
        string directory = reporter.AgentDirectory;
        switch (operation)
        {
            case "context-snapshot":
                PublishAgentContext(reporter, now);
                return true;
            case "scene-query":
                var query = new AgentSceneQuery(AgentJson.Read(Path.Combine(directory, "scene-query-request.json")));
                var camera = AgentCamera;
                if (!Double.IsInfinity(query.Radius) && camera == null)
                    throw new InvalidOperationException("Radius requires an active camera.");
                var scan = new AuthoringBrowser.AgentScan(query, camera == null ? Vector3.zero : camera.transform.position,
                    unitsPerMeter, AgentMounted, editorMount.Offset.Anchor.ToString());
                var objects = scan.Run();
                new AgentJson {
                    { "request_id", query.Id }, { "timestamp_utc", AgentJson.Timestamp() },
                    { "active_scene", SceneManager.GetActiveScene().name }, { "total_scanned", query.Scanned },
                    { "truncated", query.Truncated }, { "objects", objects }
                }.Publish(Path.Combine(directory, "scene-query-result.json"));
                return true;
            case "capture-eyes":
            case "record-start":
                if (agentRecorder != null) { detail = "Eye capture or recording already in progress."; return false; }
                AgentClip clip = null;
                if (operation == "record-start")
                {
                    var request = Path.Combine(directory, "record-request.json");
                    clip = new AgentClip(File.Exists(request) ? AgentJson.Read(request) : new AgentJson(), now);
                    if (!AgentReadback.Supported)
                    {
                        detail = "Recording requires asynchronous GPU readback.";
                        return false;
                    }
                }
                agentRecorder = new AgentEyeRecorder(directory, clip, captureWriter);
                detail = agentRecorder.Id;
                agentRecording = agentRecorder.Latest ?? agentRecording;
                agentStop = agentSyncStill = false;
                agentDirty = true;
                return true;
            case "record-stop":
                if (agentRecorder == null || agentRecorder.Clip == null) { detail = "No active recording."; return false; }
                detail = agentRecorder.Id;
                agentStop = true;
                if (agentReadback == null) agentRecorder.Stop();
                return true;
            default:
                if (!operation.StartsWith("editor-", StringComparison.Ordinal)) return false;
                if (!ApplyInWorldEditorCommand(operation, out detail)) return false;
                agentDirty = true;
                return true;
        }
    }

    void TickAgentContext()
    {
        var reporter = session ?? frameOpenXr;
        if (reporter == null || !reporter.Available || quitting) return;
        try
        {
            if (reporter == frameOpenXr)
            {
                var command = reporter.Poll(DateTime.UtcNow);
                if (command != null && command.Extension != null) AcknowledgeAgentCommand(reporter, command);
            }
            string quick = reporter.TakeQuickAction();
            if (quick != null && AgentRunning()) ApplyQuickAgentAction(reporter, quick);
            double now = InputClock();
            if (agentRecorder != null) PollAgentEyes(now);
            if (!agentDirty && (now < nextAgentSnapshot ||
                (!AgentEditing && agentPins.Items.Count == 0 && agentRecorder == null && now >= agentUntil))) return;
            PublishAgentContext(reporter, now);
        }
        catch (Exception ex) { Logger.LogWarning("Agent context unavailable. " + ex.Message); }
    }

    bool AgentRunning()
    {
#if UGEVR_MONO_D3D12
        if (mono12 != null) return enabled12 && callbacks.Running;
#endif
        return openXRRequested ? !stopXR && openXR != null : active && runtimeReady && !draining && !tracking.Paused;
    }

    void ApplyQuickAgentAction(InjectorSession reporter, string content)
    {
        var request = AgentJson.Parse(content.TrimStart('\ufeff'));
        if (request.Get("run_id", reporter.RunId) != reporter.RunId) return;
        string action = request.Get("action", request.Get("operation", request.Get("op", "")));
        switch (action)
        {
            case "capture": action = "capture-eyes"; break;
            case "record":
            case "record-toggle":
                action = agentRecorder == null ? "record-start" : "record-stop"; break;
            case "editor-toggle":
                if (AgentEditing) { action = "editor-disable"; agentPick = false; break; }
                string toggleDetail;
                agentPick = ApplyAgentCommand("editor-enable", reporter, out toggleDetail);
                if (!agentPick) Logger.LogWarning("Agent action refused. " + toggleDetail);
                return;
            case "pick":
            case "editor-pick":
                string enableDetail;
                agentPick = ApplyAgentCommand("editor-enable", reporter, out enableDetail);
                if (!agentPick) Logger.LogWarning("Agent action refused. " + enableDetail);
                return;
            case "pin": action = "editor-pin"; break;
            case "unpin": action = "editor-unpin"; break;
        }
        string detail;
        if (IsAgentCommand(action) && !ApplyAgentCommand(action, reporter, out detail))
            Logger.LogWarning("Agent action refused. " + detail);
    }

    double AgentFps()
    {
        FrameTimeSummary summary;
        return frameTimeTracker.TryComputeSummary(out summary) ? summary.VrPairsFps : 0;
    }

    void PublishAgentContext(InjectorSession reporter, double now)
    {
        agentDirty = false;
        nextAgentSnapshot = now + 2;
        PruneAgentPins();
        var camera = AgentCamera;
        var selected = AgentSelected;
        string anchor = editorMount.Offset.Anchor.ToString();
        var pins = new List<AgentJson>();
        foreach (var pin in agentPins.Items)
        {
            var item = AuthoringBrowser.DescribeAgentObject(pin, AgentMounted, anchor);
            if (item != null) pins.Add(item);
        }
        var scenes = new List<string>();
        var nearby = new List<AgentJson>();
#if UGEVR_UNITY52
        scenes.Add(SceneManager.GetActiveScene().name);
#else
        for (int i = 0; i < SceneManager.sceneCount; ++i)
        {
            var scene = SceneManager.GetSceneAt(i);
            if (scene.isLoaded) scenes.Add(scene.name);
        }
        if (selected != null || camera != null)
        {
            var center = selected == null ? camera.transform.position : selected.transform.position;
            var scan = new AuthoringBrowser.AgentScan(new AgentSceneQuery(new AgentJson()), center,
                unitsPerMeter, AgentMounted, anchor) { Nearby = true };
            nearby = scan.Run();
        }
#endif
        var size = reporter.EyeTarget;
        var pipeline = resolved.Pipeline.Kind;
        bool rendering = reporter == frameOpenXr ? frameRendering :
            active && renderActivity.Active && Time.realtimeSinceStartup - lastSubmittedAt < 3;
#if UGEVR_MONO_D3D12
        if (mono12 != null && !openXRRequested) rendering = enabled12 && submittedPairs > 0;
#endif
        new AgentJson {
            { "schema_version", 1 }, { "run_id", reporter.RunId }, { "timestamp_utc", AgentJson.Timestamp() },
            { "unity_version", Application.unityVersion }, { "render_pipeline", pipeline == RenderPipelineKind.Universal ?
                "urp" : pipeline == RenderPipelineKind.HighDefinition ? "hdrp" : "builtin" },
            { "vr_runtime", openXRRequested ? "openxr" : "openvr" }, { "loaded_scenes", scenes },
            { "active_scene", SceneManager.GetActiveScene().name },
            { "stereo", new AgentJson {
                { "rendering_active", rendering }, { "submitted_pairs", openXRRequested ? framePairs : submittedPairs },
                { "fps", AgentFps() }, { "eye_width", size == null ? 0 : size.Width },
                { "eye_height", size == null ? 0 : size.Height }, { "render_scale", renderScale ?? "1" },
                { "units_per_meter", unitsPerMeter }, { "retain_game_tilt", retainGameTilt }
            } },
            { "active_camera", AuthoringBrowser.AgentCamera(camera) },
            { "editor", new AgentJson {
                { "enabled", AgentEditing }, { "status", AgentEditing ? editorStatus : "Editor disabled" },
                { "anchor", editorAnchor.ToString() }, { "tool", editorTool.ToString() }, { "grabbing", editorGizmo.Grabbing }
            } },
            { "selected_object", AuthoringBrowser.DescribeAgentObject(selected, AgentMounted, anchor) },
            { "pinned_objects", pins }, { "nearby_objects", nearby },
            { "latest_capture", agentCapture }, { "latest_recording", agentRecording }
        }.Publish(Path.Combine(reporter.AgentDirectory, "context.json"));
    }

    partial void StopAgentContext()
    {
        if (agentPins.Items.Count != 0) agentDirty = true;
        StopInWorldEditor();
        agentPins.Items.Clear();
        agentUntil = 0;
        agentStop = true;
        agentPick = false;
        if (agentRecorder != null) agentRecorder.Stop();
        ReleaseAgentTarget();
        agentReadback = null;
    }
}
