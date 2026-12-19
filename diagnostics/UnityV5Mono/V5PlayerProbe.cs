using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

// No injector or transport reference. Only the installed BepInEx plugin
// can create the actual route. Inspect its counters by reflection.
public sealed class V5PlayerProbe : MonoBehaviour
{
    public GameObject chart;
    Camera desktop, decoy;
    Matrix4x4 desktopView, desktopProjection, desktopCulling;
    Behaviour injector;
    object lease;
    int pairs, draws;
    string failure;
    float deadline;
    bool done;
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Field(object value, string name) { return value.GetType().GetField(name, Fields).GetValue(value); }
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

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
            desktop.tag = "MainCamera";
            decoy = new GameObject("Higher depth fallback").AddComponent<Camera>();
            decoy.clearFlags = CameraClearFlags.Depth;
            decoy.cullingMask = 0;
            decoy.depth = desktop.depth + 1;
            desktop.clearFlags = CameraClearFlags.SolidColor;
            desktop.backgroundColor = Color.black;
            desktop.allowHDR = desktop.allowMSAA = false;
            desktop.nearClipPlane = .1f;
            desktop.farClipPlane = 10;
            desktop.aspect = 2;
            desktopView = desktop.worldToCameraMatrix;
            desktopProjection = desktop.projectionMatrix;
            desktopCulling = desktop.cullingMatrix;
            Camera.onPreRender += Observe;
            deadline = Time.realtimeSinceStartup + 20;
        }
        catch (Exception error) { End(error.Message); }
    }

    // Independent chart geometry: focal length 64 px, depth 1, half-IPD
    // 2 px, opposite lens shifts of 4 px, head motion 0, +8, -8 px.
    void Observe(Camera camera)
    {
        if (camera == desktop || camera == decoy) return;
        int eye = draws % 2;
        float head = pairs % 3 == 0 ? 0 : pairs % 3 == 1 ? .125f : -.125f;
        float x = head + (eye == 0 ? -.03125f : .03125f);
        var matrix = camera.projectionMatrix;
        if (draws / 2 != pairs || !camera.targetTexture || camera.targetTexture.width != 128 || camera.targetTexture.height != 64 ||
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
              Camera.main == desktop, "restoration");
    }

    void Update()
    {
        if (done) return;
        try
        {
            Check(Time.realtimeSinceStartup < deadline, "timeout");
            Check(failure == null, failure);
            if (!injector)
            {
                foreach (var candidate in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                {
                    if (!candidate || candidate.GetType().FullName != "Injector" ||
                        candidate.GetType().Assembly.GetName().Name != "UnityVRInjector") continue;
                    Check(!injector, "duplicate injector");
                    injector = candidate;
                }
                if (!injector) return;
                lease = Field(injector, "v5");
                Check(lease != null, "injector startup");
            }
            Check(!((bool)Field(injector, "stopXR")) && ReferenceEquals(Field(injector, "v5"), lease),
                "injector stopped");
            Restored();
            ulong completed = (ulong)Field(lease, "Pairs");
            if (completed == (ulong)pairs) return;
            ++pairs;
            Check(completed == (ulong)pairs && draws == pairs * 2, "pair order");
            object transport = Field(lease, "Transport");
            object id = Field(transport, "current");
            object frame = Field(id, "Frame");
            Debug.Log("UGEVR_MONO pair " + Field(frame, "Generation") + " " + Field(frame, "Number") + " " +
                Field(frame, "DisplayTime") + " " + Field(id, "Revision") + " " + Field(id, "Epoch"));
            if (pairs != 48) return;
            injector.enabled = false;
            Check((bool)Field(lease, "Closed") && Field(injector, "v5") == null &&
                injector.GetType().GetField("retainedV5", BindingFlags.Static | BindingFlags.NonPublic)
                    .GetValue(null) == null, "shutdown");
            Restored();
            End(null);
        }
        catch (Exception error) { End(error.Message); }
    }

    void End(string why)
    {
        done = true;
        Camera.onPreRender -= Observe;
        if (why == null) Debug.Log("UGEVR_MONO pass draws=96 restored=1 closed=1");
        else Debug.LogError("UGEVR_MONO refused=" + why);
        Application.Quit(why == null ? 0 : 1);
    }
}
