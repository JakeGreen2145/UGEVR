using System;
using Ugevr;
using UnityEngine;
#if UGEVR_LEGACY_UNITY
using Graphics = Ugevr.MonolithicUnity;
#endif

public partial class Injector
{
    AgentReadback agentReadback;
    RenderTexture agentTarget;
    bool agentStop, agentSyncStill;
    double agentReadbackDeadline;

    void ReleaseAgentTarget()
    {
        if (agentTarget != null) Destroy(agentTarget);
        agentTarget = null;
    }

    RenderTexture AgentBlit(RenderTexture source, int width, int height, float u, float v)
    {
        if (agentTarget == null || agentTarget.width != width || agentTarget.height != height)
        {
            ReleaseAgentTarget();
            agentTarget = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
                { hideFlags = HideFlags.HideAndDontSave, useMipMap = false, antiAliasing = 1 };
            if (!agentTarget.Create()) throw new InvalidOperationException("Agent eye target unavailable.");
        }
        Graphics.Blit(source, agentTarget, new Vector2(u, v), new Vector2(0, 0));
        return agentTarget;
    }

    // The common submission gate calls this before the next pair can reuse
    // the leased textures. A rejected or stale submission never reaches it.
    partial void CaptureAgentPair(ulong generationId, ulong frameId)
    {
        if (agentRecorder == null || agentStop || agentReadback != null || !agentRecorder.Available) return;
        var clip = agentRecorder.Clip;
        double now = InputClock();
        if (clip != null && !clip.Sample(now)) return;
        try
        {
            RenderTexture left, right;
            RigidPose head;
            float u = 1, v = 1;
            bool flip = false;
#if UGEVR_MONO_D3D12
            if (mono12 != null)
            {
                left = eyes12.Left;
                right = eyes12.Right;
                head = eyes12.Head;
            }
            else
#endif
            if (openXRRequested)
            {
                left = openXR.AgentLeft;
                right = openXR.AgentRight;
                head = openXR.AgentHead;
                if (openXR.AgentWidth > 0 && openXR.AgentHeight > 0)
                {
                    u = (float)openXR.AgentWidth / left.width;
                    v = (float)openXR.AgentHeight / left.height;
                }
            }
            else
            {
                left = targets.Current.Eyes[0];
                right = targets.Current.Eyes[1];
                head = agentHead;
                u = eyeTextureBoundsU;
                v = eyeTextureBoundsV;
                flip = eyeTextureTopDownState;
            }
            int width = Math.Max(1, (int)Math.Round(left.width * u));
            int height = Math.Max(1, (int)Math.Round(left.height * v));
            if (clip != null)
            {
                double scale = Math.Min(1, Math.Min((double)clip.Width / width, 1024.0 / height));
                width = Math.Max(1, (int)Math.Round(width * scale));
                height = Math.Max(1, (int)Math.Round(height * scale));
            }
            var frame = new AgentEyeRecorder.Frame {
                Width = width, Height = height, Rgba = AgentReadback.Supported && !agentSyncStill, Flip = flip,
                Pixels = new byte[clip == null || clip.Stereo ? 2 : 1][],
                Metadata = new AgentJson {
                    { "timestamp_utc", AgentJson.Timestamp() }, { "generation", generationId }, { "frame", frameId },
                    { "fps", AgentFps() }, { "elapsed_seconds", clip == null ? 0 : now - clip.Start },
                    { "head_pose", new AgentJson {
                        { "position", AuthoringBrowser.Coordinates(Vector(head.Position)) },
                        { "rotation", AuthoringBrowser.Coordinates(QuaternionValue(head.Rotation)) }
                    } },
                    { "active_camera", AuthoringBrowser.AgentCamera(AgentCamera) },
                    { "selected_object", AuthoringBrowser.AgentSelector(AgentSelected) }
                }
            };
            var readback = frame.Rgba ? new AgentReadback(frame) : null;
            Texture2D fallback = null;
            var previous = RenderTexture.active;
            try
            {
                for (int eye = 0; eye < frame.Pixels.Length; ++eye)
                {
                    var source = eye == 0 ? left : right;
                    if (clip != null || u != 1 || v != 1) source = AgentBlit(source, width, height, u, v);
                    if (readback != null) readback.Queue(eye, source);
                    else frame.Pixels[eye] = CaptureEye(ref fallback, source, "").Pixels;
                }
            }
            finally
            {
                RenderTexture.active = previous;
                if (fallback != null) Destroy(fallback);
            }
            if (readback == null) agentRecorder.Submit(frame);
            else
            {
                agentReadbackDeadline = now + 2;
                agentReadback = readback;
            }
        }
        catch (Exception ex) { FailAgentFrame(ex); }
    }

    void FailAgentFrame(Exception ex)
    {
        agentReadback = null;
        if (agentRecorder.Clip == null && AgentReadback.Supported && !agentSyncStill)
        {
            // A format may be unsupported even when the API exists. Retry a
            // still once using the ordinary capture path, never block a clip.
            agentSyncStill = true;
            return;
        }
        agentStop = true;
        agentRecorder.Error = ex.Message;
        agentRecorder.Stop();
    }

    void PollAgentEyes(double now)
    {
        var recorder = agentRecorder;
        if (agentReadback != null)
        {
            try
            {
                var frame = agentReadback.Poll();
                if (frame != null)
                {
                    agentReadback = null;
                    recorder.Submit(frame);
                }
                else if (now >= agentReadbackDeadline) throw new TimeoutException("Agent GPU readback timed out.");
            }
            catch (Exception ex) { FailAgentFrame(ex); }
        }
        if (recorder.Clip != null && recorder.Clip.Expired(now)) agentStop = true;
        if (agentStop && agentReadback == null) recorder.Stop();
        if (!recorder.Done)
        {
            if (recorder.Clip != null) agentRecording = recorder.Latest;
            return;
        }
        if (recorder.Error != null) Logger.LogWarning("Agent eye capture failed. " + recorder.Error);
        if (recorder.Clip != null) agentRecording = recorder.Latest;
        else if (recorder.Latest != null) agentCapture = recorder.Latest;
        agentRecorder = null;
        ReleaseAgentTarget();
        agentDirty = true;
    }
}
