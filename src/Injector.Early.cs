#if UGEVR_UNITY_EARLY
using System;
using System.Collections;
using System.Runtime.InteropServices;
using BepInEx;
using Ugevr;
using UnityEngine;
using Valve.VR;

// Unity 4 and the first Unity 5 release lack the full camera callback surface.
// Own a disabled camera instead of borrowing or patching the desktop camera.
[BepInPlugin("dev.codex.unityvrinjector", "Unity VR injector early Mono experiment", "0.2.0")]
public sealed class Injector : BaseUnityPlugin
{
    [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)]
    static extern void SetEyeTextures(IntPtr left, IntPtr right);

    readonly EngineCallbacks callbacks = new EngineCallbacks();
    readonly OpenVrFrameSchedule schedule = new OpenVrFrameSchedule();
    readonly TrackingReacquisition tracking = new TrackingReacquisition(5, true);
    readonly TrackingOrigin origin = new TrackingOrigin();
    readonly TrackedDevicePose_t[] poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    readonly TrackedDevicePose_t[] gamePoses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    readonly RenderTexture[] targets = new RenderTexture[2];
    StereoHandles handles;
    StereoSubmission submission;
    LegacyOpenVrEvents events;
    CVRSystem system;
    CVRCompositor compositor;
    GameObject rig;
    Camera eye;
    EarlyEyeWitness witness;
    EarlyCameraPolicy selection;
    int levelEpoch;
    float waitingSince = -1;
    bool submitted;

    void Awake()
    {
        if (Environment.GetEnvironmentVariable("UGEVR_UNITY_EARLY") != "1") return;
        if (!callbacks.BeginSession(Retire, null)) return;
        try
        {
            EarlyCameraPolicy.RequirePlayer(Application.unityVersion, SystemInfo.graphicsDeviceVersion);
            ExistingXr.RequireInactive();
            DontDestroyOnLoad(gameObject);
            StartCoroutine(Frames());
        }
        catch (Exception error) { Fail(error); }
        finally { callbacks.LeaveWork(); }
    }

    IEnumerator Frames()
    {
        var end = new WaitForEndOfFrame();
        while (callbacks.Running)
        {
            yield return end;
            if (!callbacks.EnterWork()) yield break;
            try { Advance(); }
            catch (Exception error) { Fail(error); }
            finally { callbacks.LeaveWork(); }
        }
    }

    void StartRuntime()
    {
        // Begin verifies native registration and the actual D3D11 device.
        events = new LegacyOpenVrEvents();
        var error = EVRInitError.None;
        system = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);
        if (system == null || error != EVRInitError.None)
            throw new InvalidOperationException("OpenVR initialization failed: " + error);
        compositor = OpenVR.Compositor;
        if (compositor == null) throw new InvalidOperationException("Missing OpenVR compositor.");
        compositor.SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
        uint width = 0, height = 0;
        system.GetRecommendedRenderTargetSize(ref width, ref height);
        var size = new EyeTargetSize(width, height, "auto", SystemInfo.maxTextureSize);
        for (int i = 0; i < targets.Length; ++i)
        {
            targets[i] = new RenderTexture(size.Width, size.Height, 24, RenderTextureFormat.ARGB32);
            if (!targets[i].Create()) throw new InvalidOperationException("Eye allocation failed.");
        }
        handles = new StereoHandles(targets[0], targets[1]);
        if (!handles.Valid) throw new InvalidOperationException("Missing or aliased eye textures.");
        rig = new GameObject("UGEVR eye");
        rig.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(rig);
        eye = rig.AddComponent<Camera>();
        eye.enabled = false;
        witness = rig.AddComponent<EarlyEyeWitness>();
        SetEyeTextures(handles.Left, handles.Right);
    }

    void Advance()
    {
        if (schedule.Expired(Time.realtimeSinceStartup))
            throw new TimeoutException("Legacy render event was not acknowledged.");
        if (schedule.AwaitingSubmit)
        {
            if (!schedule.ReadSubmit(submission, out var result)) return;
            if (result.Status != 0 || result.LeftSubmitError != 0 || result.RightSubmitError != 0 ||
                !submission.TryCommit(result.CompletedSubmitGeneration, result.CompletedSubmitFrame, out _))
                throw new InvalidOperationException("Stereo submission failed: " + result.Status + "/" +
                    result.LeftSubmitError + "/" + result.RightSubmitError);
            schedule.CompleteSubmit();
            if (!submitted) Logger.LogInfo("Early Mono OpenVR acknowledged first stereo pair.");
            submitted = true;
        }

        if (schedule.Idle)
        {
            selection = new EarlyCameraPolicy(levelEpoch);
            if (!selection.Source)
            {
                if (waitingSince < 0)
                {
                    waitingSince = Time.realtimeSinceStartup;
                    Logger.LogWarning("Waiting for an unambiguous perspective camera clearing skybox or color.");
                }
                if (events != null && Time.realtimeSinceStartup - waitingSince > 5)
                    throw new InvalidOperationException("Lost the desktop camera.");
                return;
            }
            waitingSince = -1;
            ExistingXr.RequireInactive();
            if (events == null) StartRuntime();
            if (!Ready()) return;
            schedule.BeginPose(Time.frameCount, Time.realtimeSinceStartup);
            schedule.PublishIdentity();
            events.Issue(0);
        }

        if (!schedule.PollPose(0, Time.frameCount, null, out var pose)) return;
        var status = (NativePoseCallbackStatus)pose.Status;
        if (status == NativePoseCallbackStatus.Success && pose.PoseWaitError == 0)
        {
            if (compositor.GetLastPoses(poses, gamePoses) != EVRCompositorError.None)
                throw new InvalidOperationException("OpenVR could not read the completed pose.");
            if (!poses[0].bPoseIsValid || !poses[0].bDeviceIsConnected) status = NativePoseCallbackStatus.InvalidPose;
        }
        var next = tracking.Observe(true, pose.PoseWaitError, status, Time.realtimeSinceStartup);
        if (next == PoseCallbackDisposition.RetryPose) { schedule.DropPose(); return; }
        if (next != PoseCallbackDisposition.ReadPose)
            throw new InvalidOperationException("Tracking failed: " + status + "/" + pose.PoseWaitError);
        if (!Ready()) { schedule.DropPose(); return; }
        var head = StereoOptics.Pose(poses[0].mDeviceToAbsoluteTracking);
        tracking.ConfirmValidPose();
        if (!origin.Initialized) origin.Recenter("true", head);
        var draw = new Pair(this, head);
        var optics = new StereoOptics(system);
        if (!StereoPair.Execute(ref draw, ref optics))
        {
            schedule.DropPose();
            return;
        }
        schedule.Submit(selection.Source.GetInstanceID(), false, false, Time.frameCount, Time.realtimeSinceStartup, 0);
        submission.Schedule(schedule.Generation, schedule.Frame);
        events.Issue(1);
    }

    bool Ready()
    {
        if (!callbacks.Running) return false;
        if (!eye || !witness || eye.enabled || !handles.Current(targets[0], targets[1]))
            throw new InvalidOperationException("Lost the private camera or its eye textures.");
        return selection.Current(levelEpoch);
    }

    struct Pair : IStereoPair<StereoOptics>
    {
        readonly Injector host;
        readonly RigidPose anchor, head;
        readonly float near, far;

        internal Pair(Injector host, RigidPose head)
        {
            this.host = host;
            this.head = head;
            var camera = host.selection.Source;
            near = camera.nearClipPlane;
            far = camera.farClipPlane;
            var p = camera.transform.position;
            var q = camera.transform.rotation;
            anchor = new RigidPose(new Position(p.x, p.y, p.z), new Orientation(q.x, q.y, q.z, q.w));
            host.eye.CopyFrom(camera);
            host.eye.enabled = false;
            host.eye.rect = new Rect(0, 0, 1, 1);
            host.eye.useOcclusionCulling = false;
        }

        public bool Ready(ref StereoOptics optics) => host.Ready();

        public bool Draw(ref StereoOptics optics, int index)
        {
            var pose = TrackingMath.ComposeEye(anchor, head, optics[index].EyeToHead, host.origin, 1, false);
            var p = pose.Position;
            var q = pose.Rotation;
            var camera = host.eye;
            var target = host.targets[index];
            var previous = Camera.current;
            var active = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.transform.position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                camera.transform.rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                camera.ResetWorldToCameraMatrix();
                camera.projectionMatrix = MonolithicUnity.Frustum(optics[index].Frustum(near, far), false);
                host.witness.Completed = false;
                camera.Render();
                if (!camera || !host.witness || !host.witness.Completed || camera.targetTexture != target)
                    throw new InvalidOperationException("Private eye render did not complete.");
                return true;
            }
            finally
            {
                try { if (camera) camera.targetTexture = null; }
                finally
                {
                    try { Camera.SetupCurrent(previous); }
                    finally { RenderTexture.active = active; }
                }
            }
        }
    }

    void OnLevelWasLoaded(int level) { ++levelEpoch; }
    void OnDisable() => callbacks.Stop();
    void OnDestroy() => callbacks.Stop();
    void OnApplicationQuit() => callbacks.Stop();

    void Fail(Exception error)
    {
        callbacks.Stop();
        Logger.LogError("Early Mono OpenVR stopped: " + error);
    }

    void Retire(bool final)
    {
        try
        {
            if (events != null && events.Active && schedule.BeginDrain(Time.realtimeSinceStartup))
            {
                schedule.PublishIdentity();
                events.Issue(3);
            }
        }
        catch (Exception error) { Logger.LogError("Legacy drain failed: " + error); }
        finally
        {
            // Native code retains COM references and only the terminal drain.
            // Never shut down OpenVR underneath queued render-thread work.
            try { events?.Dispose(); }
            finally
            {
                if (rig) Destroy(rig);
                foreach (var target in targets) if (target) Destroy(target);
            }
        }
    }
}

internal sealed class EarlyEyeWitness : MonoBehaviour
{
    internal bool Completed;
    void OnPostRender() { Completed = true; }
}
#endif
