using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

// No injector or transport reference. Only the installed BepInEx plugin
// can create the actual route. Recovery also replays a retired serial and
// queries the old identity without mutating the installed dispatcher.
public sealed class V5PlayerProbe : MonoBehaviour
{
    public GameObject chart;
    public int gridScaleMilli;
    public bool opticsScene, uprightScene;
    Camera desktop, decoy;
    Matrix4x4 desktopView, desktopProjection, desktopCulling;
    Behaviour injector;
    object lease;
    int pairs, draws;
    string failure;
    float deadline;
    bool done;
    bool desktopWinding;
    bool resize, targetLoss, sessionReset, requested, posted, rejected, msaa, recovery;
    int boundary;
    ulong deviceEpoch;
    RenderTexture[] originals;
    object stale;
    IntPtr oldCopy;
    int oldSerial;
    readonly RenderTexture[] targets = new RenderTexture[2];
    static object Property(object value, string name) { return value.GetType().GetProperty(name, Fields).GetValue(value, null); }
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
            bool optics = false, upright = false;
            int grid = 0;
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg != "-v5FixtureResize" && arg != "-v5FixtureTargetLoss" &&
                    arg != "-v5FixtureSessionReset" && arg != "-v5FixtureMSAA4x" &&
                    arg != "-v5FixtureMSAA4xRecovery" && arg != "-v5FixtureGrid75" &&
                    arg != "-v5FixtureGrid125" && arg != "-v5FixtureOptics" &&
                    arg != "-v5FixtureUpright") continue;
                Check(boundary == 0 && !msaa && !optics, "mixed fixture profiles");
                if (arg == "-v5FixtureUpright") { optics = upright = true; continue; }
                if (arg == "-v5FixtureOptics") { optics = true; continue; }
                if (arg == "-v5FixtureMSAA4x") { msaa = true; continue; }
                recovery = arg == "-v5FixtureMSAA4xRecovery";
                msaa = recovery;
                grid = arg == "-v5FixtureGrid75" ? 750 : arg == "-v5FixtureGrid125" ? 1250 : 0;
                resize = recovery || grid != 0 || arg == "-v5FixtureResize";
                targetLoss = arg == "-v5FixtureTargetLoss";
                sessionReset = recovery || arg == "-v5FixtureSessionReset";
                boundary = resize ? 60 : 3;
            }
            Check(optics == opticsScene && upright == uprightScene, "optics scene profile");
            Check(grid == gridScaleMilli, "grid scene profile");
            Check(chart.GetComponent<Renderer>().sharedMaterial.shader.name ==
                  (msaa ? "Hidden/UGEVR/Resolve4x" : "Unlit/Color"), "shader profile");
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
            if (msaa) desktop.renderingPath = RenderingPath.Forward;
            desktop.nearClipPlane = .1f;
            desktop.farClipPlane = 10;
            desktop.aspect = 2;
            desktopView = desktop.worldToCameraMatrix;
            desktopProjection = desktop.projectionMatrix;
            desktopCulling = desktop.cullingMatrix;
            desktopWinding = GL.invertCulling;
            Camera.onPreRender += Observe;
            deadline = Time.realtimeSinceStartup + 20;
        }
        catch (Exception error) { End(error.Message); }
    }

    bool OpticsCamera(Camera camera, int eye)
    {
        float side = eye == 0 ? -1 : 1;
        float half = pairs % 2 == 0 ? .027f : .036f;
        float slope = pairs % 4 < 2 ? 0 : side * .04f;
        var direction = new Vector3(slope, 0, 1).normalized;
        var m = camera.projectionMatrix;
        return Vector3.Distance(camera.transform.position, new Vector3(side * half, 0, 0)) <= .0001f &&
            Vector3.Distance(camera.transform.forward, direction) <= .0001f &&
            Vector3.Distance(camera.transform.up, Vector3.up) <= .0001f &&
            Mathf.Abs(m.m00 - 1) <= .0001f && Mathf.Abs(m.m11 + (eye == 0 ? 2 : 64f / 31)) <= .0001f &&
            Mathf.Abs(m.m02 - (eye == 0 ? -.03125f : .015625f)) <= .0001f &&
            Mathf.Abs(m.m12) <= .0001f;
    }

    bool BaselineCamera(Camera camera, int eye)
    {
        float head = pairs % 3 == 0 ? 0 : pairs % 3 == 1 ? .125f : -.125f;
        float x = head + (eye == 0 ? -.03125f : .03125f);
        var m = camera.projectionMatrix;
        return Vector3.Distance(camera.transform.position, new Vector3(x, 0, 0)) <= .0001f &&
            Mathf.Abs(m.m00 - 1) <= .0001f && Mathf.Abs(m.m11 + 2) <= .0001f &&
            Mathf.Abs(m.m02 - (eye == 0 ? -.0625f : .0625f)) <= .0001f && Mathf.Abs(m.m12) <= .0001f;
    }

    void Observe(Camera camera)
    {
        if (camera == desktop || camera == decoy) return;
        int eye = draws % 2;
        int scale = resize && pairs >= 60 ? 2 : 1;
        int width = (gridScaleMilli == 750 ? 96 : gridScaleMilli == 1250 ? 160 : 128) * scale;
        var target = camera.targetTexture;
        if (draws / 2 != pairs || !target || !target.IsCreated() || target.width != width || target.height != width / 2 ||
            !(opticsScene ? OpticsCamera(camera, eye) : BaselineCamera(camera, eye)))
        { failure = "camera oracle"; return; }
        var gpu = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
        float vertical = opticsScene && eye == 1 ? 64f / 31 : 2;
        if (GL.invertCulling == desktopWinding || !(Mathf.Abs(gpu.m11 - vertical) <= .0001f &&
            Mathf.Abs(gpu.m12) <= .0001f))
        { failure = "render target orientation"; return; }
        if (!ValidView(target) || (gridScaleMilli != 0 && !(Mathf.Abs(camera.aspect - 2) <= .0001f)) ||
             (msaa && (!camera.allowMSAA || camera.actualRenderingPath != RenderingPath.Forward)))
        { failure = "eye view"; return; }
        if (boundary != 0 || msaa || opticsScene)
        {
            if (pairs == 0 || pairs == boundary)
            {
                if (boundary != 0 && pairs == boundary)
                {
                    foreach (var old in originals)
                        if (ReferenceEquals(old, target) || (old && old.IsCreated()))
                        { failure = "old target"; return; }
                }
                targets[eye] = target;
            }
            if (!ReferenceEquals(targets[eye], target) || (eye == 1 && targets[0] == target))
            { failure = "eye alias or drift"; return; }
            if (boundary != 0 && pairs == boundary && eye == 1)
            {
                // GL receives this before the new Stage call. WARP separately
                // forces delivery while the replacement ticket is armed.
                GL.IssuePluginEvent(oldCopy, oldSerial);
                posted = true;
            }
        }
        ++draws;
    }

    bool ValidView(RenderTexture target)
    {
        return target && target.IsCreated() && target.dimension == TextureDimension.Tex2D &&
            !target.sRGB && !target.useMipMap && target.format == RenderTextureFormat.ARGB32 &&
            target.graphicsFormat == GraphicsFormat.R8G8B8A8_UNorm &&
            target.antiAliasing == (msaa ? 4 : 1) && target.bindTextureMS == msaa;
    }

    void CheckRetiredEyes(object transport)
    {
        var binding = Field(lease, "eyes");
        var owner = Field(binding, "eyes");
        var camera = (Camera)Field(owner, "eye");
        var pointers = (IntPtr[])Field(owner, "pointers");
        Check((bool)Field(transport, "Resolve4x") == msaa && ReferenceEquals(Field(owner, "transport"), transport) &&
              ReferenceEquals(Field(owner, "source"), desktop) && !(bool)Field(owner, "pending") &&
              !(bool)Field(owner, "busy") && !(bool)Field(binding, "busy") &&
              camera && !camera.enabled && !camera.targetTexture && camera.allowMSAA == msaa &&
              (int)Property(transport, "LastSerial") == pairs && pointers[0] != pointers[1], "resolve owner");
        for (int i = 0; i < 2; ++i)
            Check(ReferenceEquals(Field(binding, i == 0 ? "left" : "right"), targets[i]) &&
                  ValidView(targets[i]) && RenderTexture.active != targets[i] && pointers[i] != IntPtr.Zero &&
                  targets[i].GetNativeTexturePtr() == pointers[i], "resolve target");
    }

    // Update sees Pairs advance only after V5Retired completed both fences.
    // Never release a camera attachment or a resource from another binding.
    void LoseRightEye()
    {
        var binding = Field(lease, "eyes");
        var owner = Field(binding, "eyes");
        var camera = (Camera)Field(owner, "eye");
        Check(pairs == 3 && draws == 6 && !(bool)Field(owner, "pending") &&
            camera && !camera.enabled && !camera.targetTexture &&
            !(bool)Field(owner, "busy") && !(bool)Field(binding, "busy") &&
            (ulong)Property(binding, "Revision") == 1 &&
            ReferenceEquals(Field(binding, "left"), targets[0]) &&
            ReferenceEquals(Field(binding, "right"), targets[1]) &&
            targets[0] && targets[1] && targets[0] != targets[1] &&
            targets[0].IsCreated() && targets[1].IsCreated() &&
            RenderTexture.active != targets[1], "unsafe target loss");
        targets[1].Release();
        Check(targets[0].IsCreated() && !targets[1].IsCreated(), "loss not isolated");
        Debug.Log("UGEVR_MONO loss retired=3 right=lost left=created");
    }

    void Restored()
    {
        Check(desktop && desktop.enabled && !desktop.targetTexture && desktop.transform.position == Vector3.zero &&
              desktop.transform.rotation == Quaternion.identity && desktop.worldToCameraMatrix.Equals(desktopView) &&
              desktop.projectionMatrix.Equals(desktopProjection) && desktop.cullingMatrix.Equals(desktopCulling) &&
              !desktop.allowMSAA && Camera.main == desktop && GL.invertCulling == desktopWinding, "restoration");
    }

    bool RequestReset(object identity)
    {
        var binding = Field(lease, "eyes");
        return (bool)binding.GetType().GetMethod("RequestSessionReset", Fields)
            .Invoke(binding, new object[] { identity });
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
                // This fixture inspects idle targets and injects losses between pairs.
                lease.GetType().GetField("Continuous", Fields).SetValue(lease, false);
            }
            Check(!((bool)Field(injector, "stopXR")) && ReferenceEquals(Field(injector, "v5"), lease),
                "injector stopped");
            Restored();
            ulong completed = (ulong)Field(lease, "Pairs");
            object transport = Field(lease, "Transport");
            Check((bool)Field(transport, "Resolve4x") == msaa, "transport profile");
            int resetAt = recovery ? 63 : 3;
            if (sessionReset && !requested && draws == 2 * resetAt)
            {
                // Stage ran last LateUpdate. Neither managed retirement
                // nor another prediction can run until this Update returns.
                object pending = Field(transport, "current");
                Check(pairs == resetAt - 1 && completed == (ulong)pairs &&
                      (int)Property(transport, "LastSerial") == resetAt &&
                      RequestReset(pending) && !RequestReset(pending), "reset admission");
                requested = true;
                Debug.Log("UGEVR_MONO reset pending=" + resetAt + " duplicate=refused");
            }
            if (boundary != 0 && pairs == boundary && draws == 2 * (boundary + 1) && !rejected)
            {
                // Update precedes the issuer's next LateUpdate retirement poll.
                Check(posted && completed == (ulong)boundary && (int)Property(transport, "LastSerial") == boundary + 1,
                    "replacement schedule");
                var retired = transport.GetType().GetMethod("V5Retired", BindingFlags.NonPublic | BindingFlags.Static);
                Check((int)retired.Invoke(null, new object[] { stale }) == -1, "stale retirement accepted");
                if (sessionReset) Check(!RequestReset(stale), "old generation reset accepted");
                rejected = true;
                if (recovery)
                    Debug.Log("UGEVR_MONO rebound posted=" + oldSerial + " stale=refused oldReset=refused released=1");
            }
            if (completed == (ulong)pairs) return;
            ++pairs;
            Check(completed == (ulong)pairs && draws == pairs * 2, "pair order");
            object id = Field(transport, "current");
            object frame = Field(id, "Frame");
            if (recovery || gridScaleMilli != 0 || opticsScene)
            {
                ulong generation = pairs <= 60 ? 1UL : pairs <= 63 ? 2UL : 3UL;
                if (pairs == 1) deviceEpoch = (ulong)Field(id, "Epoch");
                Check(deviceEpoch != 0 && (ulong)Field(id, "Epoch") == deviceEpoch &&
                      (ulong)Field(id, "Revision") == generation && (ulong)Field(frame, "Generation") == generation &&
                      (ulong)Field(frame, "Number") == completed &&
                      (long)Field(frame, "DisplayTime") == 123456789L + (pairs - 1) * 11111111L, "recovery identity");
            }
            string receipt = "";
            if (boundary != 0)
            {
                int serial = (int)Property(transport, "LastSerial");
                Check(serial == pairs && (pairs <= boundary || rejected), "GL serial");
                if (pairs == boundary)
                {
                    originals = (RenderTexture[])targets.Clone();
                    stale = id;
                    oldCopy = (IntPtr)Property(transport, "LastCopy");
                    oldSerial = serial;
                    Check(oldCopy != IntPtr.Zero, "missing old callback");
                }
                receipt = " " + targets[0].width + "x" + targets[0].height + " serial=" + serial;
            }
            if (gridScaleMilli != 0)
            {
                CheckRetiredEyes(transport);
                int rw = (int)Property(transport, "RecommendedWidth"), rh = (int)Property(transport, "RecommendedHeight");
                int w = (int)Property(transport, "AllocatedWidth"), h = (int)Property(transport, "AllocatedHeight");
                int milli = (int)Field(transport, "ScaleMilli");
                Check(milli == gridScaleMilli && rw == (pairs <= 60 ? 128 : 256) && rw == rh * 2 &&
                      w == h * 2 && w * 1000 == rw * milli && h * 1000 == rh * milli, "scaled extent");
                foreach (var target in targets) Check(target.width == w && target.height == h, "allocation");
                receipt += " recommended=" + rw + "x" + rh + " allocated=" + w + "x" + h +
                    " scaleMilli=" + milli + " aspect=2 frustum=1 owner=1";
            }
            if (opticsScene)
            {
                CheckRetiredEyes(transport);
                receipt = " 128x64 serial=" + pairs + " optics=" + ((pairs - 1) % 4) +
                    " poses=2 frusta=2 owner=1" + (uprightScene ? " chart=upper-right gpuY=positive winding=restored" : "");
            }
            if (msaa)
            {
                CheckRetiredEyes(transport);
                if (!recovery) receipt = " 128x64 serial=" + pairs;
                receipt += " view=R8G8B8A8_UNorm samples=4 bindMS=1 owner=1";
            }
            Debug.Log("UGEVR_MONO pair " + Field(frame, "Generation") + " " + Field(frame, "Number") + " " +
                Field(frame, "DisplayTime") + " " + Field(id, "Revision") + " " + Field(id, "Epoch") + receipt);
            if (targetLoss && pairs == boundary) LoseRightEye();
            if (recovery && pairs == 61)
            {
                Check(posted && rejected && oldSerial == 60, "resize proof");
                boundary = resetAt;
                posted = rejected = false;
            }
            if (sessionReset && pairs == resetAt)
            {
                Check(requested && targets[0].IsCreated() && targets[1].IsCreated() &&
                    !RequestReset(stale), "reset before retirement");
                Debug.Log("UGEVR_MONO reset retired=" + resetAt + " both=created");
            }
            if (pairs != (boundary != 0 ? boundary + 3 : 48)) return;
            injector.enabled = false;
            Check((bool)Field(lease, "Closed") && Field(injector, "v5") == null &&
                injector.GetType().GetField("retainedV5", BindingFlags.Static | BindingFlags.NonPublic)
                    .GetValue(null) == null, "shutdown");
            Restored();
            if (boundary != 0 || msaa || opticsScene)
                foreach (var target in targets) Check(!target || !target.IsCreated(), "target retained");
            End(null);
        }
        catch (Exception error) { End(error.Message); }
    }

    void End(string why)
    {
        done = true;
        Camera.onPreRender -= Observe;
        if (why == null) Debug.Log("UGEVR_MONO pass draws=" + draws + " restored=1 closed=1" +
            (boundary != 0 ? " stalePosted=" + oldSerial + " staleRejected=1 released=1" : "") +
            (sessionReset ? " oldReset=refused" : "") + ((opticsScene || msaa && !recovery) ? " released=1" : ""));
        else Debug.LogError("UGEVR_MONO refused=" + why);
        Application.Quit(why == null ? 0 : 1);
    }
}
