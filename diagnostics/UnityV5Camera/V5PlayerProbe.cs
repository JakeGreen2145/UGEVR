using System;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

public sealed class V5PlayerProbe : MonoBehaviour
{
    public GameObject chart;
    const string Dll = "UgevrV5Player";
    [StructLayout(LayoutKind.Sequential)]
    struct Identity { public ulong Generation, Number; public long Time; public ulong Revision, Epoch; }

    [DllImport(Dll)] static extern IntPtr ProbeBootstrap();
    [DllImport(Dll)] static extern int ProbeInitialized();
    [DllImport(Dll)] static extern int CameraPredict(IntPtr left, IntPtr right, ulong revision, out Identity id, out Prediction frame);
    [DllImport(Dll)] static extern int ProbeValidate(ref Identity identity, ulong revision);
    [DllImport(Dll)] static extern IntPtr ProbeStage(IntPtr left, IntPtr right, out int eventId);
    [DllImport(Dll)] static extern int ProbePoll();
    [DllImport(Dll)] static extern IntPtr ProbeSeal();
    [DllImport(Dll)] static extern int ProbeFinished();
    [DllImport(Dll)] static extern IntPtr ProbeReport();
    static string Report() { return Marshal.PtrToStringAnsi(ProbeReport()); }

    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    sealed class Transport : IV5StereoTransport
    {
        Identity id;
        bool sealedRoute;
        public Prediction Predict(IntPtr left, IntPtr right, ulong revision)
        {
            Prediction pair;
            Check(CameraPredict(left, right, revision, out id, out pair) == 1, "prediction");
            Validate(revision, pair);
            return pair;
        }
        void Validate(ulong revision, Prediction pair)
        {
            Check(pair.Id.Generation == id.Generation && pair.Id.Number == id.Number &&
                  pair.Id.DisplayTime == id.Time && ProbeValidate(ref id, revision) == 1, "identity");
        }
        public void Stage(IntPtr left, IntPtr right, ulong revision, Prediction pair)
        {
            Validate(revision, pair);
            int eventId;
            var callback = ProbeStage(left, right, out eventId);
            Check(callback != IntPtr.Zero, "stage");
            GL.IssuePluginEvent(callback, eventId);
        }
        public bool Retired(ulong revision, Prediction pair)
        {
            Validate(revision, pair);
            int status = ProbePoll();
            Check(status >= 0, "poll " + status);
            if (status == 0) return false;
            Debug.Log("UGEVR_CAMERA pair " + Report() + " managed=" + id.Generation + "," +
                      id.Number + "," + id.Time + "," + id.Revision + "," + id.Epoch);
            return true;
        }
        public bool Stop()
        {
            if (!sealedRoute)
            {
                sealedRoute = true;
                var marker = ProbeSeal();
                Check(marker != IntPtr.Zero, "seal");
                GL.IssuePluginEvent(marker, 0);
                return false;
            }
            int status = ProbeFinished();
            Check(status >= 0, "drain");
            return status == 1;
        }
    }

    readonly Transport transport = new Transport();
    V5StereoCamera owner;
    Camera desktop;
    RenderTexture left, right;
    int pairs, draws, ticks;
    bool stopping, done, loaded;
    string failure;
    float deadline;
    Matrix4x4 desktopView, desktopProjection, desktopCulling;
    RenderTexture active;

    static RenderTexture Eye()
    {
        var eye = new RenderTexture(128, 64, 24, GraphicsFormat.R8G8B8A8_UNorm);
        eye.useMipMap = false;
        eye.antiAliasing = 1;
        Check(eye.Create() && eye.graphicsFormat == GraphicsFormat.R8G8B8A8_UNorm, "target");
        return eye;
    }

    void Start()
    {
        try
        {
            Check(!Application.isEditor && Application.platform == RuntimePlatform.WindowsPlayer &&
                  IntPtr.Size == 8 && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 &&
                  Application.unityVersion == "2019.4.31f1" && GraphicsSettings.renderPipelineAsset == null, "player");
            Check(chart && chart.GetComponent<Renderer>().sharedMaterial.shader.isSupported, "chart");
            Application.runInBackground = true;
            desktop = new GameObject("Desktop").AddComponent<Camera>();
            desktop.clearFlags = CameraClearFlags.SolidColor;
            desktop.backgroundColor = Color.black;
            desktop.allowHDR = desktop.allowMSAA = false;
            desktop.nearClipPlane = .1f;
            desktop.farClipPlane = 10;
            desktop.aspect = 2;
            desktopView = desktop.worldToCameraMatrix;
            desktopProjection = desktop.projectionMatrix;
            desktopCulling = desktop.cullingMatrix;
            var boot = ProbeBootstrap();
            loaded = true;
            Check(boot != IntPtr.Zero, "bootstrap");
            GL.IssuePluginEvent(boot, 0);
            deadline = Time.realtimeSinceStartup + 8;
        }
        catch (Exception error) { End(error.Message); }
    }

    // Independent chart geometry: focal length 64 px, depth 1, half-IPD
    // 2 px, opposite lens shifts of 4 px, head motion 0, +8, -8 px.
    void Observe(Camera camera)
    {
        if (camera == desktop) return;
        int eye = draws % 2;
        float head = pairs == 0 ? 0 : pairs == 1 ? .125f : -.125f;
        float x = head + (eye == 0 ? -.03125f : .03125f);
        var matrix = camera.projectionMatrix;
        if (draws / 2 != pairs || camera.targetTexture != (eye == 0 ? left : right) ||
            Vector3.Distance(camera.transform.position, new Vector3(x, 0, 0)) > .0001f ||
            Mathf.Abs(matrix.m00 - 1) > .0001f || Mathf.Abs(matrix.m11 - 2) > .0001f ||
            Mathf.Abs(matrix.m02 - (eye == 0 ? -.0625f : .0625f)) > .0001f ||
            Mathf.Abs(matrix.m12) > .0001f) failure = "camera oracle";
        ++draws;
    }

    void Restored()
    {
        Check(desktop && desktop.enabled && !desktop.targetTexture && desktop.transform.position == Vector3.zero &&
              desktop.transform.rotation == Quaternion.identity && desktop.worldToCameraMatrix.Equals(desktopView) &&
              desktop.projectionMatrix.Equals(desktopProjection) && desktop.cullingMatrix.Equals(desktopCulling) &&
              RenderTexture.active == active, "restoration");
    }

    void Update()
    {
        if (done) return;
        try
        {
            Check(++ticks <= (stopping ? 60 : 360) && Time.realtimeSinceStartup < deadline, "timeout");
            if (stopping)
            {
                if (!(owner == null ? transport.Stop() : owner.Stop())) return;
                if (failure == null)
                {
                    Restored();
                    Check(draws == 6 && pairs == 3, "draw count");
                    left.Release();
                    right.Release();
                }
                End(failure);
                return;
            }
            if (owner == null)
            {
                int status = ProbeInitialized();
                Check(status >= 0, "initialization");
                if (status == 0) return;
                left = Eye();
                right = Eye();
                ulong revision = ((ulong)(uint)left.GetInstanceID() << 32) | (uint)right.GetInstanceID();
                owner = new V5StereoCamera(desktop, left, right, revision, new TrackingOrigin(), 1, transport);
                Camera.onPreRender += Observe;
            }
            active = RenderTexture.active;
            bool complete = owner.Tick();
            Restored();
            Check(failure == null, failure);
            if (!complete || ++pairs < 3) return;
        }
        catch (Exception error)
        {
            if (stopping) { End(failure ?? error.Message); return; }
            failure = failure ?? error.Message;
        }
        Camera.onPreRender -= Observe;
        stopping = true;
        ticks = 0;
        deadline = Time.realtimeSinceStartup + 3;
    }

    void End(string reason)
    {
        done = true;
        Camera.onPreRender -= Observe;
        if (reason == null) Debug.Log("UGEVR_CAMERA pass draws=6 restored=1 " + Report());
        else Debug.LogError("UGEVR_CAMERA refused=" + reason + " " + (loaded ? Report() : "unloaded"));
        Application.Quit(reason == null ? 0 : 1);
    }
}
