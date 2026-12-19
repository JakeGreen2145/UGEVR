using System;
using System.IO;
using System.Runtime.InteropServices;
using Ugevr;
using Ugevr.Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Host = Ugevr.OpenXRD3D11Host;

[DefaultExecutionOrder(1000)]
public sealed class StereoScenario : MonoBehaviour
{
    [DllImport("openxr_loader", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeBind(IntPtr texture);
    [DllImport("openxr_loader", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeRead(out ulong submitted, out ulong valid, out ulong time, out int failure);

    public GameObject marker;
    Camera desktop;
    RenderTexture bootstrap;
    CooperativeStereo route;
    int passes, pairs, drains;
    bool stopping, done;
    string failure;
    string loader;
    Matrix4x4 projection, view, culling;
    Rect rect;
    int mask;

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
            desktop = new GameObject("Desktop").AddComponent<Camera>();
            desktop.tag = "MainCamera";
            desktop.clearFlags = CameraClearFlags.SolidColor;
            desktop.backgroundColor = Color.black;
            desktop.nearClipPlane = .05f;
            desktop.farClipPlane = 10;
            desktop.allowHDR = desktop.allowMSAA = false;
            bootstrap = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Check(bootstrap.Create() && ProbeBind(bootstrap.GetNativeTexturePtr()) == 1, "ProbeBind");
            Report("bound=d3d11 pipeline=builtin");
        }
        catch (Exception e) { Fail(e); }
    }

    void CheckCamera()
    {
        Check(desktop && desktop.enabled && Camera.main == desktop && !desktop.targetTexture &&
            desktop.transform.position.Equals(Vector3.zero) && desktop.transform.rotation.Equals(Quaternion.identity) &&
            desktop.projectionMatrix.Equals(projection) && desktop.worldToCameraMatrix.Equals(view) &&
            desktop.cullingMatrix.Equals(culling) && desktop.rect.Equals(rect) && desktop.cullingMask == mask &&
            desktop.clearFlags == CameraClearFlags.SolidColor && desktop.backgroundColor.Equals(Color.black) &&
            desktop.nearClipPlane == .05f && desktop.farClipPlane == 10, "Desktop restoration");
    }

    void Advance()
    {
        Check(++passes <= 360, "Projection timeout");
        if (route == null)
        {
            projection = desktop.projectionMatrix;
            view = desktop.worldToCameraMatrix;
            culling = desktop.cullingMatrix;
            mask = desktop.cullingMask;
            rect = desktop.rect;
            route = new CooperativeStereo(loader);
            Report("scheduler=IssuePluginEventAndData,ExecuteCommandBuffer");
        }
        if (pairs == 8)
        {
            Host.Status status;
            if (!route.Read(out status)) return;
            Check(status.State != Host.Phase.Failed, "Host " + status);
            if (status.Finished != 9) return;
            Check(status.LastOutcome == Host.Outcome.Submitted, "Last completion " + status);
            stopping = true;
            return;
        }
        CheckCamera();
        marker.transform.position = new Vector3((pairs * 4 - 14) * .4f / 128, 0, .4f);
        var active = RenderTexture.active;
        OpenXRD3D11Handoff.Frame frame;
        var pass = route.Pump(out frame);
        Check(RenderTexture.active == active, "Active texture restoration");
        CheckCamera();
        if (pass == OpenXRD3D11Scheduler.Pass.Submitted)
        {
            ++pairs;
            Report("pair=" + pairs + " generation=" + frame.Generation + " frame=" + frame.Number +
                " time=" + frame.DisplayTime + " restored=yes");
            Check(frame.Generation == 1 && frame.Number == (ulong)pairs + 1 &&
                frame.DisplayTime == pairs * 11111111L, "Prediction identity");
        }
    }

    void Fail(Exception e)
    {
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
                CheckCamera();
                ulong submitted, valid, time;
                int error;
                Check(ProbeRead(out submitted, out valid, out time, out error) == 1, "ProbeRead");
                Report("submitted=" + submitted + " valid=" + valid + " time=" + time + " error=" + error);
                Check(submitted == 8 && valid == 8 && time == 88888888 && error == 0, "Stereo pixels");
            }
        }
        catch (Exception e) { Fail(e); }
        StartupCamera.Disable();
        Snapshot sample;
        if (StartupCamera.Read(out sample)) Fail(new Exception("Native camera remained readable"));
        if (bootstrap) { bootstrap.Release(); Destroy(bootstrap); }
        done = true;
        if (failure == null) Report("restored=yes stopped=yes passes=" + passes);
        Application.Quit(failure == null ? 0 : 1);
    }
}
