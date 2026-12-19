using System;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

public sealed class V5PlayerProbe : MonoBehaviour
{
    public GameObject chart;
    const string Dll = "UgevrV5Transport";
    const int Count = 48;
    [DllImport(Dll)] static extern int FixtureBind(IntPtr left, IntPtr right, ulong revision);
    [DllImport(Dll)] static extern int FixtureRead(ref V5RenderTransport.Identity id);
    [DllImport(Dll)] static extern IntPtr FixtureReport();
    [DllImport(Dll)] static extern int FixtureDrain();
    static string Report() { return Marshal.PtrToStringAnsi(FixtureReport()); }

    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    readonly V5RenderTransport transport = new V5RenderTransport(GL.IssuePluginEvent);
    bool reading;
    V5StereoCamera owner;
    Camera desktop;
    RenderTexture left, right;
    int pairs, draws, ticks;
    bool stopping, done, bootIssued;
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
            transport.Start();
            bootIssued = true;
            deadline = Time.realtimeSinceStartup + 20;
        }
        catch (Exception error) { End(error.Message); }
    }

    // Independent chart geometry: focal length 64 px, depth 1, half-IPD
    // 2 px, opposite lens shifts of 4 px, head motion 0, +8, -8 px.
    void Observe(Camera camera)
    {
        if (camera == desktop) return;
        int eye = draws % 2;
        float head = pairs % 3 == 0 ? 0 : pairs % 3 == 1 ? .125f : -.125f;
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
            Check(++ticks <= (stopping ? 180 : 1800) && Time.realtimeSinceStartup < deadline, "timeout");
            if (stopping)
            {
                if (!(owner == null ? transport.Stop() : owner.Stop())) return;
                if (FixtureDrain() == 0) return;
                if (failure == null)
                {
                    Restored();
                    Check(draws == Count * 2 && pairs == Count, "draw count");
                    left.Release();
                    right.Release();
                }
                End(failure);
                return;
            }
            if (owner == null)
            {
                if (!transport.Initialized()) return;
                left = Eye();
                right = Eye();
                ulong revision = ((ulong)(uint)left.GetInstanceID() << 32) | (uint)right.GetInstanceID();
                Check(FixtureBind(left.GetNativeTexturePtr(), right.GetNativeTexturePtr(), revision) == 1, "bind");
                owner = new V5StereoCamera(desktop, left, right, revision, new TrackingOrigin(), 1, transport);
                Camera.onPreRender += Observe;
            }
            active = RenderTexture.active;
            if (!reading) reading = owner.Tick();
            Restored();
            Check(failure == null, failure);
            if (!reading) return;
            var id = transport.Current;
            int status = FixtureRead(ref id);
            Check(status >= 0, "readback " + status);
            if (status == 0) return;
            Debug.Log("UGEVR_TRANSPORT pair " + Report() + " managed=" + id.Frame.Generation + "," +
                id.Frame.Number + "," + id.Frame.DisplayTime + "," + id.Revision + "," + id.Epoch);
            reading = false;
            if (++pairs < Count) return;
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
        if (reason == null) Debug.Log("UGEVR_TRANSPORT pass draws=96 restored=1 " + Report());
        else Debug.LogError("UGEVR_TRANSPORT refused=" + reason + " " + (bootIssued ? Report() : "before-bootstrap-return"));
        Application.Quit(reason == null ? 0 : 1);
    }
}
