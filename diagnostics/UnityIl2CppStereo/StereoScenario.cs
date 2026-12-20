using System;
using System.IO;
using System.Runtime.InteropServices;
using Ugevr;
using Ugevr.Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Host = Ugevr.OpenXRD3D11Host;

#if !STEREO_OFFLINE
[DefaultExecutionOrder(1000)]
public sealed class StereoScenario : MonoBehaviour
{
    [DllImport("openxr_loader", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeBind(IntPtr texture);
    [DllImport("openxr_loader", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeRead(out ulong submitted, out ulong valid, out ulong time, out int failure);

    [DllImport("openxr_loader", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeEnableLocal(uint mode);
    [DllImport("openxr_loader", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeReadLocal(out uint events, out uint empty);

    bool local, steady, changeScene;
    PreRenderProbe preRender;
    SceneHandoff handoff;
    int unloads;
    public GameObject marker;
    Camera desktop;
    RenderTexture bootstrap;
    CooperativeStereo route;
    int passes, pairs, drains;
    bool stopping, done;
    string failure;
    string loader;
    DesktopState activeDesktop, retired;
    int cameraGeneration;

    sealed class DesktopState
    {
        readonly Camera camera;
        readonly Matrix4x4 projection, view, culling;
        readonly Rect rect;
        readonly int mask;
        internal readonly Vector3 Position;

        internal DesktopState(Camera source, Vector3 position)
        {
            camera = source;
            Position = position;
            projection = source.projectionMatrix;
            view = source.worldToCameraMatrix;
            culling = source.cullingMatrix;
            mask = source.cullingMask;
            rect = source.rect;
        }

        internal void Verify(bool active)
        {
            Check(camera && camera.enabled == active && !camera.targetTexture &&
                camera.transform.position.Equals(Position) && camera.transform.rotation.Equals(Quaternion.identity) &&
                camera.projectionMatrix.Equals(projection) && camera.worldToCameraMatrix.Equals(view) &&
                camera.cullingMatrix.Equals(culling) && camera.rect.Equals(rect) && camera.cullingMask == mask &&
                camera.clearFlags == CameraClearFlags.SolidColor && camera.backgroundColor.Equals(Color.black) &&
                !camera.allowHDR && !camera.allowMSAA && camera.nearClipPlane == .05f && camera.farClipPlane == 10,
                "Desktop restoration");
        }

        internal Camera Source { get { return camera; } }
    }

    static void Check(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    static void Report(string value) { Debug.Log("AOT_STEREO " + value); }

    void Start()
    {
        try
        {
            loader = Path.GetFullPath(Path.Combine(Application.dataPath, "Plugins/x86_64/openxr_loader.dll"));
            Check(!Application.isEditor && Application.unityVersion == "2019.4.31f1", "Player version");
            Check(SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "D3D11 unavailable");
            Check(ViewmodelPass.BuiltIn, "Built-in unavailable");
            Check(File.Exists(loader), "Scripted loader missing");
            Check(marker && marker.GetComponent<Renderer>(), "Missing marker renderer");
            var material = marker.GetComponent<Renderer>().sharedMaterial;
            Check(material && material.shader && material.shader.name == "Unlit/Color", "Marker material");
            Check(material.shader.isSupported, "Unlit/Color unsupported");
            Report("marker=Unlit/Color supported=yes");
            var args = Environment.GetCommandLineArgs();
            local = Array.IndexOf(args, "-ugevrLocalChange") >= 0;
            steady = Array.IndexOf(args, "-ugevrSteady") >= 0;
            changeScene = Array.IndexOf(args, "-ugevrSceneChange") >= 0;
            Check(!(local && steady) && !(changeScene && (local || steady)), "Conflicting scenario");
            int probe = Array.IndexOf(args, "-ugevrPreRender");
            if (probe >= 0)
            {
                Check(!local && !steady && !changeScene && probe == Array.LastIndexOf(args, "-ugevrPreRender"),
                    "Conflicting pre-render consent");
                preRender = new PreRenderProbe();
                steady = true;
            }
            if (local)
            {
                Check(ProbeEnableLocal(1) == 1, "LOCAL fixture refused");
                OpenXRBuiltInOwner.Local = new LocalProof();
            }
            CreateDesktop(Vector3.zero);
            bootstrap = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Check(bootstrap.Create() && ProbeBind(bootstrap.GetNativeTexturePtr()) == 1, "ProbeBind");
            Report("bound=d3d11 pipeline=builtin");
        }
        catch (Exception e) { Fail(e); }
    }

    void CreateDesktop(Vector3 position)
    {
        desktop = new GameObject("Desktop").AddComponent<Camera>();
        desktop.tag = "MainCamera";
        desktop.clearFlags = CameraClearFlags.SolidColor;
        desktop.backgroundColor = Color.black;
        desktop.nearClipPlane = .05f;
        desktop.farClipPlane = 10;
        desktop.allowHDR = desktop.allowMSAA = false;
        desktop.transform.position = position;
    }

    void CheckCamera()
    {
        Check(ReferenceEquals(Camera.main, desktop), "Wrong main camera");
        activeDesktop.Verify(true);
        if (retired != null) retired.Verify(false);
    }

    void Reacquire()
    {
        Snapshot sample;
        Camera source;
        Check(StartupCamera.ReadSource(out sample, out source) && ReferenceEquals(source, desktop) &&
            sample.generation == 2 && sample.destroyed == 0, "Replacement publication");
        Check(!route.TryReacquire(retired.Source), "Accepted retired camera");
        Check(route.TryReacquire(desktop) && !route.TryReacquire(desktop), "Replacement selection");
        cameraGeneration = sample.generation;
        activeDesktop = new DesktopState(desktop, Vector3.right);
        CheckCamera();
        Report("replacement=2 stale=refused retired=restored");
    }

    void Unloaded(Scene removed)
    {
        if (removed.handle == handoff.OldScene) ++unloads;
    }

    void OnDestroy()
    {
        SceneManager.sceneUnloaded -= Unloaded;
        if (preRender != null) preRender.Close();
    }

    sealed class PreRenderProbe
    {
        Camera target, other;
        RenderTexture texture;
        RenderWindow window;
        int frame, targetId;

        Camera Create(string label)
        {
            var camera = new GameObject(label).AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.targetTexture = texture;
            return camera;
        }

        void Selected(Camera camera) { window.Observe(camera, camera.GetInstanceID(), Time.frameCount, false); }
        void Witness(Camera camera) { window.Observe(camera, camera.GetInstanceID(), Time.frameCount, true); }

        void Render(Camera camera, string step, bool subscribed)
        {
            var active = RenderTexture.active;
            int id = camera.GetInstanceID();
            Check(ReferenceEquals(camera, target) ? id == targetId : id != targetId, "Pre-render camera drift");
            window.Begin(camera, id, frame, subscribed);
            Camera.onPreRender += Witness;
            try { camera.Render(); }
            finally
            {
                Camera.onPreRender -= Witness;
                RenderTexture.active = active;
            }
            Check(Time.frameCount == frame && camera && !camera.enabled && camera.targetTexture == texture,
                "Pre-render scope changed");
            Report("prerender=" + step + " camera=" + id + " frame=" + frame + " " + window.End());
        }

        internal void Step(int pass)
        {
            int current = Time.frameCount;
            Check(current >= 0 && (pass == 1 || current == frame + 1), "Pre-render frame drift");
            frame = current;
            if (pass == 1)
            {
                texture = new RenderTexture(16, 16, 24, RenderTextureFormat.ARGB32);
                Check(texture.Create(), "Pre-render texture");
                target = Create("Selected");
                other = Create("Distractor");
                targetId = target.GetInstanceID();
                Check(targetId != 0 && targetId != other.GetInstanceID(), "Camera alias");
                window = new RenderWindow(target);
                Camera.onPreRender += Selected;
                try
                {
                    Render(other, "filtered", true);
                    Render(target, "accepted", true);
                }
                finally { Camera.onPreRender -= Selected; }
                Report("prerender=unsubscribed");
            }
            else Render(target, "silent", false);
        }

        internal void Close()
        {
            Camera.onPreRender -= Selected;
            Camera.onPreRender -= Witness;
            if (other) { other.targetTexture = null; Destroy(other.gameObject); other = null; }
            if (target) { target.targetTexture = null; Destroy(target.gameObject); target = null; }
            if (texture) { texture.Release(); Destroy(texture); texture = null; }
        }
    }

    bool AwaitScene()
    {
        if (unloads == 0) return false;
        var next = SceneManager.GetActiveScene();
        Check(unloads == 1 && next.buildIndex == 1 && next.isLoaded, "Unexpected scene unload");
        if (ReferenceEquals(desktop, handoff.OldCamera))
        {
            handoff.VerifyGap(next.handle);
            Report("scene=unloaded camera=absent old=invalid");
            CreateDesktop(Vector3.right);
            Check(!route.TryReacquire(desktop), "Unpublished scene camera");
            return false;
        }
        handoff.Resume(desktop, next.handle);
        cameraGeneration = 2;
        activeDesktop = new DesktopState(desktop, Vector3.right);
        CheckCamera();
        Report("scene=loaded camera=2 late=refused");
        return true;
    }

    void Advance()
    {
        Check(++passes <= 360, "Projection timeout");
        if (preRender != null && passes <= 3)
        {
            if (passes == 1) activeDesktop = new DesktopState(desktop, Vector3.zero);
            CheckCamera();
            preRender.Step(passes);
            if (passes == 3) preRender.Close();
            CheckCamera();
            return;
        }
        if (route == null)
        {
            activeDesktop = new DesktopState(desktop, Vector3.zero);
            Snapshot initial;
            Check(StartupCamera.Read(out initial) && initial.generation == 1, "Initial publication");
            cameraGeneration = initial.generation;
            route = new CooperativeStereo(loader);
            Report("scheduler=IssuePluginEventAndData,ExecuteCommandBuffer");
        }
        if (handoff != null && cameraGeneration == 1 && !AwaitScene()) return;
        if (retired != null && cameraGeneration == 1) Reacquire();
        if (pairs == 8)
        {
            Host.Status status;
            if (!route.Read(out status)) return;
            Check(status.State != Host.Phase.Failed, "Host " + status);
            if (status.Finished != (local ? 10UL : 9UL) || status.Tick != (local ? 11 : 10)) return;
            Check(status.LastOutcome == Host.Outcome.Submitted, "Last completion " + status);
            stopping = true;
            return;
        }
        CheckCamera();
        marker.transform.position = activeDesktop.Position + new Vector3((pairs * 4 - 14) * .4f / 128, 0, .4f);
        var active = RenderTexture.active;
        OpenXRD3D11Handoff.Frame frame;
        var pass = route.Pump(cameraGeneration, out frame);
        Check(pass != OpenXRD3D11Scheduler.Pass.Refused, "Current camera refused");
        Check(RenderTexture.active == active, "Active texture restoration");
        CheckCamera();
        if (pass == OpenXRD3D11Scheduler.Pass.Submitted)
        {
            ++pairs;
            if (local)
            {
                Check(OpenXRBuiltInOwner.Local.Observed == pairs, "Missing LOCAL observation");
                if (pairs == 2) Report("local=changed generation=2 frame=4 stale=refused");
            }
            Report("pair=" + pairs + " generation=" + frame.Generation + " frame=" + frame.Number +
                " time=" + frame.DisplayTime + " camera=" + cameraGeneration + " restored=yes");
            bool shifted = local && pairs > 1;
            int period = shifted ? pairs + 1 : pairs;
            Check(frame.Generation == (shifted ? 2UL : 1UL) && frame.Number == (ulong)period + 1 &&
                frame.DisplayTime == period * 11111111L, "Prediction identity");
            if (changeScene && pairs == 4)
            {
                handoff = new SceneHandoff(route, desktop, cameraGeneration);
                DontDestroyOnLoad(gameObject);
                DontDestroyOnLoad(marker);
                SceneManager.sceneUnloaded += Unloaded;
                SceneManager.LoadScene(1, LoadSceneMode.Single);
            }
            else if (!local && !steady && pairs == 4)
            {
                retired = activeDesktop;
                desktop.enabled = false;
                desktop.tag = "Untagged";
                CreateDesktop(Vector3.right);
                Check(!route.TryReacquire(desktop), "Accepted unpublished camera");
            }
        }
    }

    void Fail(Exception e)
    {
        if (preRender != null) preRender.Close();
        if (failure == null)
        {
            failure = e.ToString();
            Debug.LogError("AOT_STEREO failed=" + failure);
        }
        stopping = true;
    }

    void LateUpdate()
    {
        if (done) return;
        if (!stopping)
        {
            try { Advance(); }
            catch (Exception e) { Fail(e); }
            return;
        }
        try
        {
            if (route != null)
            {
                if (!route.TryDrain())
                {
                    Check(++drains < 120, "Drain timeout");
                    return;
                }
                Host.Status s;
                Check(route.Read(out s), "No drain status");
                Report("cleanup " + s + " color=" + s.DestroyColor + " space=" + s.DestroySpace +
                    " session=" + s.DestroySession + " instance=" + s.DestroyInstance);
                Check(s.State == Host.Phase.Drained && s.Failure == int.MinValue && s.DestroyColor == 0 &&
                    s.DestroySpace == 0 && s.DestroySession == 0 && s.DestroyInstance == 0, "Host teardown");
                if (changeScene && failure == null)
                {
                    Check(unloads == 1 && cameraGeneration == 2, "Scene handoff incomplete");
                    handoff.RequireRefused();
                    Report("scene=drained late=refused");
                }
                CheckCamera();
                if (local)
                {
                    uint events, empty;
                    Check(ProbeReadLocal(out events, out empty) == 1, "ProbeReadLocal");
                    OpenXRBuiltInOwner.Local.VerifyDrain(s, events, empty);
                    Report("local=drained events=" + events + " empty=" + empty);
                }
                ulong submitted, valid, time;
                int error;
                Check(ProbeRead(out submitted, out valid, out time, out error) == 1, "ProbeRead");
                Report("submitted=" + submitted + " valid=" + valid + " time=" + time + " error=" + error);
                Check(submitted == 8 && valid == 8 && time == (local ? 99999999UL : 88888888UL) && error == 0, "Stereo pixels");
            }
        }
        catch (Exception e) { Fail(e); }
        SceneManager.sceneUnloaded -= Unloaded;
        StartupCamera.Disable();
        Snapshot sample;
        if (StartupCamera.Read(out sample)) Fail(new Exception("Native camera remained readable"));
        if (bootstrap) { bootstrap.Release(); Destroy(bootstrap); }
        done = true;
        if (failure == null) Report("restored=yes stopped=yes passes=" + passes);
        Application.Quit(failure == null ? 0 : 1);
    }
}
#endif

// Synchronous delivery only. Latch unexpected callbacks because Unity can
// catch exceptions from delegates instead of propagating them to Render().
internal sealed class RenderWindow
{
    readonly Camera target;
    Camera expected;
    int id, frame, observed, accepted, witnessed;
    bool subscribed, invalid;

    internal RenderWindow(Camera target) { this.target = target; }

    internal void Begin(Camera camera, int identity, int current, bool listening)
    {
        if (invalid || !ReferenceEquals(expected, null) || ReferenceEquals(camera, null) || identity == 0)
            throw new InvalidOperationException("Invalid render window");
        expected = camera;
        id = identity;
        frame = current;
        subscribed = listening;
        observed = accepted = witnessed = 0;
    }

    internal void Observe(Camera camera, int identity, int current, bool witness)
    {
        if (ReferenceEquals(expected, null) || !ReferenceEquals(camera, expected) || identity != id || current != frame)
            invalid = true;
        else if (witness) ++witnessed;
        else
        {
            ++observed;
            if (ReferenceEquals(camera, target)) ++accepted;
        }
    }

    internal string End()
    {
        if (invalid || witnessed != 1 || observed != (subscribed ? 1 : 0) ||
            accepted != (subscribed && ReferenceEquals(expected, target) ? 1 : 0))
            throw new InvalidOperationException("Pre-render callback mismatch");
        expected = null;
        return "witness=" + witnessed + " observed=" + observed + " accepted=" + accepted;
    }
}

// Keep the callback identity captured in scene zero even after reacquisition.
// Also compiled into the desktop controls with the real native snapshot bridge.
internal sealed class SceneHandoff
{
    readonly CooperativeStereo route;
    readonly int generation;
    internal readonly Camera OldCamera;
    internal readonly int OldScene;

    internal SceneHandoff(CooperativeStereo route, Camera camera, int generation)
    {
        this.route = route;
        this.generation = generation;
        OldCamera = camera;
        OldScene = camera.gameObject.scene.handle;
    }

    internal void RequireRefused()
    {
        OpenXRD3D11Handoff.Frame frame;
        if (route.Pump(generation, out frame) != OpenXRD3D11Scheduler.Pass.Refused ||
            frame.Generation != 0 || frame.Number != 0 || frame.DisplayTime != 0)
            throw new InvalidOperationException("Late scene callback accepted");
    }

    internal void VerifyGap(int scene)
    {
        Snapshot sample;
        Camera retained;
        if (scene == OldScene || OldCamera != null || StartupCamera.ReadSource(out sample, out retained) ||
            !StartupCamera.Read(out sample) || sample.generation != generation || sample.camera != 0 ||
            sample.scene != 0 || sample.destroyed != 1 || sample.x != 0 || sample.y != 0 || sample.z != 0 ||
            sample.qx != 0 || sample.qy != 0 || sample.qz != 0 || sample.qw != 0 || route.TryReacquire(OldCamera))
            throw new InvalidOperationException("Scene camera still available");
        RequireRefused();
    }

    internal void Resume(Camera camera, int scene)
    {
        Snapshot sample;
        Camera retained;
        if (scene == OldScene || OldCamera != null || !StartupCamera.ReadSource(out sample, out retained) ||
            !ReferenceEquals(retained, camera) || sample.scene != scene || sample.generation != generation + 1 ||
            sample.destroyed != 0 || !route.TryReacquire(camera) || route.TryReacquire(OldCamera))
            throw new InvalidOperationException("Scene camera reacquisition");
        RequireRefused();
    }
}

// The fixture owns one route. Observe the validated pair while the host still
// holds the taken prediction, before either texture is offered for submission.
namespace Ugevr
{
    internal sealed partial class OpenXRD3D11Scheduler
    {
        internal void RequireStaleRefusal(OpenXRD3D11Handoff.Frame current)
        {
            Host.Status status;
            if (!host.Read(out status) || status.State != Host.Phase.Running || status.Generation != 2 ||
                status.Tick != 4 || status.Finished != 3 || status.LastOutcome != Host.Outcome.Skipped)
                throw new InvalidOperationException("Missing LOCAL boundary");
            current.Generation = 1; // Keep the live frame number and display time.
            if (host.Skip(delegate {}, current)) throw new InvalidOperationException("Stale LOCAL ticket");
        }
    }

    internal sealed partial class OpenXRBuiltInOwner
    {
        internal static LocalProof Local;

        partial void CapturePose(OpenXRStereo pair)
        {
            if (Local != null) Local.Observe(pair, calibratedGeneration, origin, scheduler);
        }
    }

    internal sealed class LocalProof
    {
        internal int Observed { get; private set; }

        static bool Near(double value, double expected) { return Math.Abs(value - expected) < .000001; }

        internal void Observe(OpenXRStereo pair, ulong calibrated, TrackingOrigin origin,
            OpenXRD3D11Scheduler scheduler)
        {
            ulong generation = Observed == 0 ? 1UL : 2UL;
            int period = Observed == 0 ? 1 : Observed + 2;
            double center = Observed == 0 ? 0 : .125;
            if (Observed >= 8 || pair.Id.Generation != generation || calibrated != generation ||
                pair.Id.Number != (ulong)period + 1 || pair.Id.DisplayTime != period * 11111111L ||
                !origin.Initialized || !Near(origin.Center.X, center) || !Near(pair.Head.Position.X, center) ||
                !Near(pair.Left.EyeToHead.Position.X, -.032) || !Near(pair.Right.EyeToHead.Position.X, .032))
                throw new InvalidOperationException("LOCAL calibration or stereo mismatch");
            if (Observed == 1) scheduler.RequireStaleRefusal(pair.Id);
            ++Observed;
        }

        internal void VerifyDrain(Host.Status status, uint events, uint empty)
        {
            if (Observed != 8 || events != 1 || empty != 1 || status.State != Host.Phase.Drained ||
                status.Tick != 11 || status.Finished != 11 || status.LastOutcome != Host.Outcome.Skipped ||
                status.DestroyColor != 0 || status.DestroySpace != 0 || status.DestroySession != 0 ||
                status.DestroyInstance != 0)
                throw new InvalidOperationException("LOCAL drain or boundary receipt");
        }
    }
}
