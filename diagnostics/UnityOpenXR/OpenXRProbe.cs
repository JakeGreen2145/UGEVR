using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;

// In injected mode observe the plugin after its LateUpdate. Never pump or drain it here.
[DefaultExecutionOrder(1000)]
public sealed partial class OpenXRProbe : MonoBehaviour
{
    // Compiled only into the sleep fixture.
    partial void StartSleepEyes(ref bool attached);
    partial void CheckSleepEyes(ulong pair, ref string suffix);
    partial void FinishSleepEyes(ref string suffix);
    partial void StopSleepEyes();

    // Implemented only in the separate scaled-depth player.
    partial void StartScaleObservation();
    partial void ArmClipChange(ref bool deferred);
    partial void ObserveClipRefusal();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr module);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Bind(IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Describe(IntPtr texture, [Out] uint[] desc);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadPixels(out ulong submitted, out ulong validPairs, out ulong lastDisplayTime, out int failure);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int EnableCycle();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadFocus(out uint visible, out uint empty, out uint resumed);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadRestart(out uint begins, out uint ends);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadLoss(out uint created, out uint lost, out uint retired);
    ReadLoss loss;
    ReadLoss actionCounts;
    uint jitter;
    ulong TargetPairs { get { return jitter == 0 ? 8UL : 22UL; } }
    void CloseJitter()
    {
        if (jitter == 0 || localPlayer == null) return;
        var observer = (IDisposable)localPlayer.Target;
        localPlayer = null;
        observer.Dispose();
    }
    void OnDestroy() { CloseJitter(); }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ExpectBindings();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr ReadBinding(uint row);
    ReadBinding readBinding;
    Action<ulong, ulong, ulong, ulong, RenderTexture, RenderTexture> localPlayer;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int EnableColor(uint offer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadColor(out uint selected, out uint left, out uint right);
    ReadColor color;
    uint offer;
    bool refused;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadLocal(out uint events, out uint empty);
    ReadLocal local;
    bool overlap;
    string activeSpace;
    int terminalPasses;
    ReadFocus focus;
    ReadFocus sleep;
    ReadRestart restart;
    EnableCycle resize;
    bool replacedOwner;
    string loader;
    RenderTexture[] originalEyes;
    ulong generation, resumedGeneration;

    IntPtr module;
    ReadPixels pixels;
    ulong scheduled, lastTime, lastFrame;

    object Status()
    {
        var args = new object[] { null };
        return (bool)read.Invoke(owner, args) ? args[0] : null;
    }

    static object Field(object value, string name)
    {
        return value.GetType().GetField(name, Instance).GetValue(value);
    }

    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    public Shader shader;

    public void CheckDepthShader()
    {
        if (!shader || shader.name != "Unlit/Color" || !shader.isSupported)
            throw new InvalidOperationException("Missing or unsupported depth marker shader");
        var material = new Material(shader);
        try
        {
            if (material.passCount < 1) throw new InvalidOperationException("No Unlit/Color pass for depth marker");
            Debug.Log("OPENXR_PROBE_DEPTH_SHADER stage=" + (Application.isEditor ? "editor" : "player") +
                " api=" + SystemInfo.graphicsDeviceType + " shader=" + shader.name +
                " passes=" + material.passCount + " renderer=" + SystemInfo.graphicsDeviceName);
        }
        finally
        {
            if (Application.isPlaying) Destroy(material);
            else DestroyImmediate(material);
        }
    }
    object owner;
    Behaviour injector;
    bool injected, matchedDepth;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);

    bool ObserveSubmission()
    {
        if (!injected) return pump.Invoke(owner, new object[] { desktop }).ToString() == "Submitted";
        if (!injector || !injector.isActiveAndEnabled || (bool)Field(injector, "stopXR"))
            throw new InvalidOperationException("Injector stopped early");
        ulong count = (ulong)owner.GetType().GetProperty("Submitted", Instance).GetValue(owner, null);
        if (count == scheduled) return false;
        if (count != scheduled + 1 || !ReferenceEquals(Field(Field(owner, "selection"), "camera"), desktop))
            throw new InvalidOperationException("Missing callback or wrong desktop camera");
        return true;
    }

    void VerifyLossDrain(uint index)
    {
        var status = Status();
        uint created, lost, retired;
        ulong submitted, valid, time;
        int error;
        if (!(bool)owner.GetType().GetProperty("Drained", Instance).GetValue(owner, null) ||
            Field(owner, "left") != null || Field(owner, "right") != null ||
            status == null || (ulong)Field(status, "Generation") != 0 || (int)Field(status, "SessionState") != 7 ||
            Field(status, "State").ToString() != "Drained" || Field(status, "RequiredRestart").ToString() != "Session" ||
            (int)Field(status, "Stage") != 9 || (int)Field(status, "Tick") != 3 ||
            (ulong)Field(status, "Finished") != 2 || Field(status, "LastOutcome").ToString() != "Submitted")
            throw new InvalidOperationException("Missing session loss retirement " + status);
        foreach (string name in new[] { "DestroyColor", "DestroySpace", "DestroySession", "DestroyInstance" })
            if ((int)Field(status, name) != 0) throw new InvalidOperationException(name + " failed");
        if (loss(out created, out lost, out retired) != 1 || created != index || lost != index || retired != index ||
            pixels(out submitted, out valid, out time, out error) != 1 || error != 0 ||
            submitted != index || valid != submitted || time != lastTime)
            throw new InvalidOperationException("Missing native loss or pixel evidence for owner " + index);
        Debug.Log("OPENXR_PROBE_LOSS_DRAIN owner=" + index + " created=" + created + " lost=" + lost +
            " retired=" + retired + " valid=" + valid + " time=" + time + " " + status +
            " color=0 space=0 session=0 instance=0");
    }

    void ObserveLoss()
    {
        if (!injector || !injector.isActiveAndEnabled || Field(injector, "system") != null ||
            (bool)Field(injector, "runtimeReady") || GetModuleHandle("openvr_api.dll") != IntPtr.Zero ||
            GetModuleHandle("UnityVRRenderBridge.dll") != IntPtr.Zero)
            throw new InvalidOperationException("Inactive injector or mixed runtime");
        object active = Field(injector, "openXR");
        bool terminal = (bool)Field(injector, "stopXR");
        if (!ReferenceEquals(owner, active))
        {
            if (active == null || replacedOwner || scheduled != 1 || terminal || !(bool)Field(injector, "restartedXR"))
                throw new InvalidOperationException("Unexpected owner replacement");
            VerifyLossDrain(1);
            owner = active;
            replacedOwner = true;
        }
        if (terminal)
        {
            if (!replacedOwner || scheduled != 2 || !(bool)Field(injector, "restartedXR"))
                throw new InvalidOperationException("Early terminal stop " + Status());
            if (++terminalPasses < 3) return;
            VerifyLossDrain(2);
            Debug.Log("OPENXR_PROBE_LOSS_STOP replacements=1 terminalPasses=3 openvr=absent");
            stopping = true;
            return;
        }
        if (terminalPasses != 0) throw new InvalidOperationException("Terminal stop reversed");
        ulong count = (ulong)owner.GetType().GetProperty("Submitted", Instance).GetValue(owner, null);
        ulong index = replacedOwner ? 2UL : 1UL;
        if (count > 1 || (count == 0 && scheduled == index))
            throw new InvalidOperationException("Unexpected owner pair count");
        if (count == 0 || scheduled == index) return;
        var frame = owner.GetType().GetProperty("LastScheduled", Instance).GetValue(owner, null);
        var left = (RenderTexture)Field(owner, "left");
        var right = (RenderTexture)Field(owner, "right");
        if (!ReferenceEquals(Field(Field(owner, "selection"), "camera"), desktop) ||
            !left || !right || left == right || !left.IsCreated() || !right.IsCreated() ||
            (ulong)Field(frame, "Generation") != index || (ulong)Field(frame, "Number") != 2 ||
            (long)Field(frame, "DisplayTime") != (long)index * 11111111L)
            throw new InvalidOperationException("Loss pair identity mismatch");
        if (!replacedOwner) originalEyes = new[] { left, right };
        else foreach (var original in originalEyes)
            if (ReferenceEquals(original, left) || ReferenceEquals(original, right))
                throw new InvalidOperationException("Replacement reused a retired eye");
        scheduled = index;
        lastTime = (ulong)(long)Field(frame, "DisplayTime");
        Debug.Log("OPENXR_PROBE_LOSS_PAIR generation=" + Field(frame, "Generation") +
            " frame=" + Field(frame, "Number") + " time=" + lastTime + " fresh=yes camera=main");
        marker.transform.position = new Vector3(-10 * .4f / 128, 0, .4f);
    }

    void SynchronizeRenderThread()
    {
        var previous = RenderTexture.active;
        var pixel = new Texture2D(1, 1);
        try
        {
            RenderTexture.active = bootstrap;
            pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
        }
        finally { RenderTexture.active = previous; Destroy(pixel); }
    }

    void FinishInjected()
    {
        // Depth already synchronized this pair before advancing the marker.
        if (!matchedDepth) SynchronizeRenderThread();
        var status = Status();
        if (status == null || (ulong)Field(status, "Finished") != lastFrame ||
            Field(status, "LastOutcome").ToString() != "Submitted")
            throw new InvalidOperationException("Final completion missing");
        bool deferred = false;
        ArmClipChange(ref deferred);
        if (deferred) return;
        injector.enabled = false;
        if (!(bool)owner.GetType().GetProperty("Drained", Instance).GetValue(owner, null) ||
            Field(injector, "system") != null || (bool)Field(injector, "runtimeReady") ||
            GetModuleHandle("openvr_api.dll") != IntPtr.Zero || GetModuleHandle("UnityVRRenderBridge.dll") != IntPtr.Zero)
            throw new InvalidOperationException("Missing disable drain or mixed runtime");
        Debug.Log("OPENXR_PROBE_INJECTOR camera=main pairs=" + TargetPairs + " openvr=absent stop=disable");
        if (matchedDepth)
        {
            var verified = (EnableCycle)Marshal.GetDelegateForFunctionPointer(
                GetProcAddress(module, "ProbeDepthVerified"), typeof(EnableCycle));
            if (verified() != 1) throw new InvalidOperationException("Missing matched depth projection or drain");
            Debug.Log("OPENXR_PROBE_DEPTH d24=8 reversed=yes near=0.05 far=10 drain=yes");
        }
        stopping = true;
    }

    MethodInfo pump, drain, read;
    Camera desktop;
    EdgeOcclusionProbe edgeOcclusion;
    GameObject marker;
    RenderTexture bootstrap;
    bool stopping, done, exclusive;
    int passes, drains;
    string failure;

    void Start()
    {
        try
        {
            var root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            injected = Array.IndexOf(Environment.GetCommandLineArgs(), "-ugevrOpenXR") >= 0;
            loader = Path.Combine(root, "openxr_loader.dll");
            if (Application.isEditor || !File.Exists(loader) || File.Exists(Path.Combine(root, "openvr_api.dll")) ||
                Directory.Exists(Path.Combine(root, "BepInEx")) != injected || !shader || !shader.isSupported)
                throw new InvalidOperationException("Expected an isolated probe player");
            desktop = new GameObject("Desktop").AddComponent<Camera>();
            if (injected)
            {
                desktop.tag = "MainCamera";
                var decoy = new GameObject("Higher depth decoy").AddComponent<Camera>();
                decoy.depth = desktop.depth + 1;
                decoy.transform.position = Vector3.right * 10;
            }
            desktop.clearFlags = CameraClearFlags.SolidColor;
            desktop.backgroundColor = Color.black;
            desktop.nearClipPlane = .05f;
            desktop.farClipPlane = 10;
            desktop.allowHDR = desktop.allowMSAA = false;
            marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.transform.position = new Vector3(0, 0, .4f);
            marker.transform.localScale = new Vector3(.08f, .08f, .01f);
            var material = new Material(shader);
            if (shader.name == "Unlit/Color") material.color = Color.white;
            marker.GetComponent<Renderer>().sharedMaterial = material;
            bootstrap = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            // Restrict dependency lookup to the private fixture directory and System32.
            module = LoadLibraryExW(loader, IntPtr.Zero, 0x1100);
            if (module == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            string[] args = Environment.GetCommandLineArgs();
            matchedDepth = Array.IndexOf(args, "-ugevrDepth") >= 0;
            if (matchedDepth &&
                (!injected || SystemInfo.graphicsDeviceVendorID != 0x1414 || SystemInfo.graphicsDeviceID != 0x008c ||
                 SystemInfo.graphicsDeviceName != "Microsoft Basic Render Driver" ||
                 SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11))
                throw new InvalidOperationException("Matched depth observation requires packaged D3D11 WARP");
            if (matchedDepth)
            {
                CheckDepthShader();
                Debug.Log(String.Format("OPENXR_PROBE_DEPTH_DEVICE api={0} vendor={1:x4} device={2:x4} renderer={3}",
                    SystemInfo.graphicsDeviceType, SystemInfo.graphicsDeviceVendorID, SystemInfo.graphicsDeviceID,
                    SystemInfo.graphicsDeviceName));
            }
            if (Array.IndexOf(args, "-ugevrPairedActions") >= 0)
                actionCounts = (ReadLoss)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeReadActions"), typeof(ReadLoss));
            int choice = Array.IndexOf(args, "-ugevrProbeJitter");
            if (choice >= 0)
            {
                if (!injected || actionCounts == null || Array.IndexOf(args, "-ugevrLocalActionClient") < 0 ||
                    Array.LastIndexOf(args, "-ugevrProbeJitter") != choice || choice + 1 >= args.Length)
                    throw new InvalidOperationException("Invalid jitter route");
                jitter = args[choice+1] == "Touch" ? 1u : args[choice+1] == "Index" ? 2u : 0u;
                var enable = (EnableColor)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeEnableJitter"), typeof(EnableColor));
                if (jitter == 0 || enable(jitter) != 1) throw new InvalidOperationException("Invalid jitter profile");
            }
            if (Array.IndexOf(args, "-ugevrProbeBindings") >= 0)
            {
                if (!injected || actionCounts == null || Array.IndexOf(args, "-ugevrLocalActionClient") >= 0)
                    throw new InvalidOperationException("Expected the recording action probe");
                var expect = (ExpectBindings)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeExpectCustomBindings"), typeof(ExpectBindings));
                expect();
                readBinding = (ReadBinding)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeSuggestedPath"), typeof(ReadBinding));
            }
            bool focusCycle = Array.IndexOf(args, "-ugevrFocusCycle") >= 0;
            bool sleepCycle = Array.IndexOf(args, "-ugevrSleepCycle") >= 0;
            bool restartCycle = Array.IndexOf(args, "-ugevrRestartCycle") >= 0;
            bool resizeCycle = Array.IndexOf(args, "-ugevrResizeCycle") >= 0;
            int colorArg = Array.IndexOf(args, "-ugevrColor");
            int localArg = Array.IndexOf(args, "-ugevrLocal");
            if (sleepCycle)
            {
                if (!injected || focusCycle || restartCycle || resizeCycle || matchedDepth || actionCounts != null ||
                    colorArg >= 0 || localArg >= 0 || Array.IndexOf(args, "-ugevrSessionLoss") >= 0 ||
                    Array.IndexOf(args, "-ugevrEdgeOcclusion") >= 0)
                    throw new InvalidOperationException("Sleep requires the standalone packaged probe");
                sleep = (ReadFocus)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeReadSleep"), typeof(ReadFocus));
                bool attached = false;
                StartSleepEyes(ref attached);
                if (!attached) throw new InvalidOperationException("Missing sleep eye observer");
            }
            if (Array.IndexOf(args, "-ugevrEdgeOcclusion") >= 0)
            {
                if (!injected || focusCycle || restartCycle || resizeCycle || colorArg >= 0 || localArg >= 0 ||
                    Array.IndexOf(args, "-ugevrSessionLoss") >= 0)
                    throw new InvalidOperationException("Edge occlusion requires the baseline packaged probe");
                edgeOcclusion = gameObject.AddComponent<EdgeOcclusionProbe>();
                edgeOcclusion.Initialize(shader);
            }
            if (localArg >= 0)
            {
                if (!injected || focusCycle || restartCycle || resizeCycle || colorArg >= 0 ||
                    Array.IndexOf(args, "-ugevrSessionLoss") >= 0)
                    throw new InvalidOperationException("Conflicting LOCAL probe configuration");
                overlap = args[localArg + 1] == "overlap";
                var enable = (EnableColor)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeEnableLocal"), typeof(EnableColor));
                local = (ReadLocal)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeReadLocal"), typeof(ReadLocal));
                if (enable(overlap ? 2u : 1u) != 1) throw new InvalidOperationException("LOCAL fixture refused");
            }
            if (colorArg >= 0)
            {
                activeSpace = QualitySettings.activeColorSpace.ToString();
                if (!injected || focusCycle || restartCycle || resizeCycle ||
                    Array.IndexOf(args, "-ugevrSessionLoss") >= 0 || shader.name != "Hidden/UGEVR/ProbeColor" ||
                    args[colorArg + 1] != activeSpace || (activeSpace != "Linear" && activeSpace != "Gamma"))
                    throw new InvalidOperationException("Unexpected color probe configuration " + activeSpace);
                offer = UInt32.Parse(args[colorArg + 2]);
                refused = offer == 87;
                var enable = (EnableColor)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, activeSpace == "Gamma" ? "ProbeEnableGammaColor" : "ProbeEnableColor"), typeof(EnableColor));
                color = (ReadColor)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeReadColor"), typeof(ReadColor));
                if (enable(offer) != 1) throw new InvalidOperationException("Color fixture refused");
            }
            if ((focusCycle && restartCycle) || (resizeCycle && (focusCycle || restartCycle)))
                throw new InvalidOperationException("Conflicting probe cycles");
            if (Array.IndexOf(args, "-ugevrSessionLoss") >= 0)
            {
                if (!injected || focusCycle || restartCycle || resizeCycle)
                    throw new InvalidOperationException("Loss requires standalone packaged injection");
                loss = (ReadLoss)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeReadLoss"), typeof(ReadLoss));
                var enable = (EnableCycle)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeEnableLossCycle"), typeof(EnableCycle));
                if (enable() != 1) throw new InvalidOperationException("Loss fixture refused");
            }
            if (resizeCycle)
                resize = (EnableCycle)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbePrepareResize"), typeof(EnableCycle));
            if (focusCycle || restartCycle || sleepCycle)
            {
                if (restartCycle)
                    restart = (ReadRestart)Marshal.GetDelegateForFunctionPointer(
                        GetProcAddress(module, "ProbeReadRestart"), typeof(ReadRestart));
                var enable = (EnableCycle)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, sleepCycle ? "ProbeEnableSleepCycle" :
                        restartCycle ? "ProbeEnableRestartCycle" : "ProbeEnableFocusCycle"),
                    typeof(EnableCycle));
                focus = (ReadFocus)Marshal.GetDelegateForFunctionPointer(
                    GetProcAddress(module, "ProbeReadFocus"), typeof(ReadFocus));
                if (enable() != 1) throw new InvalidOperationException("Focus fixture refused");
            }
            var bind = (Bind)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module, "ProbeBind"), typeof(Bind));
            pixels = (ReadPixels)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module, "ProbeRead"), typeof(ReadPixels));
            if (!bootstrap.Create() || bind(bootstrap.GetNativeTexturePtr()) != 1)
                throw new InvalidOperationException("Cannot bind scripted loader to Unity device");
            Assembly assembly = null;
            if (injected)
            {
                foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                    if (loaded.GetName().Name == "UnityVRInjector") assembly = loaded;
                if (assembly == null) throw new InvalidOperationException("BepInEx did not load injector");
                var plugins = Resources.FindObjectsOfTypeAll(assembly.GetType("Injector", true));
                if (plugins.Length != 1) throw new InvalidOperationException("Expected exactly one injector");
                injector = (Behaviour)plugins[0];
                owner = Field(injector, "openXR");
                if (owner == null) throw new InvalidOperationException("OpenXR startup refused");
                exclusive = true;
                if (Array.IndexOf(args, "-ugevrLocalActionClient") >= 0)
                {
                    if (actionCounts == null) throw new InvalidOperationException("Missing paired action source");
                    var observer = Assembly.LoadFrom(Path.Combine(root, "LocalActionObserver.dll"));
                    localPlayer = (Action<ulong, ulong, ulong, ulong, RenderTexture, RenderTexture>)observer.GetType(jitter == 0 ? "LocalActionObserver" : "WestConfirmObserver", true)
                        .GetMethod("Attach", BindingFlags.Public | BindingFlags.Static).Invoke(null, jitter == 0 ? new object[] { injector } : new object[] { injector, jitter });
                    if (localPlayer == null) throw new InvalidOperationException("Missing local player observer");
                }
                marker.transform.position = new Vector3(-14 * .4f / 128, 0, .4f);
            }
            else assembly = Assembly.LoadFrom(Path.Combine(root, "UnityVRInjector.dll"));
            var type = assembly.GetType("Ugevr.OpenXRBuiltInOwner", true);
            pump = type.GetMethod("Pump", Instance);
            drain = type.GetMethod("TryDrain", Instance);
            read = type.GetMethod("Read", Instance);
            if (pump == null || drain == null || read == null) throw new MissingMethodException("Owner API");
            StartScaleObservation();
            if (!injected) CreateOwner();
        }
        catch (Exception ex) { Fail(ex); }
    }

    void CreateOwner()
    {
        exclusive = true;
        owner = Activator.CreateInstance(pump.DeclaringType, Instance, null,
            new object[] { loader, new Func<bool>(() => exclusive), 1.0, true }, null);
    }

    void CheckResizeFrame(object frame, ulong number, ulong time)
    {
        ulong current = (ulong)Field(frame, "Generation");
        if (current != (replacedOwner ? 2UL : 1UL) || number != scheduled % 4 + 2 ||
            time != (scheduled + (replacedOwner ? 2UL : 1UL)) * 11111111UL)
            throw new InvalidOperationException("Wrong resize frame identity");
        var eyes = new[] { (RenderTexture)Field(owner, "left"), (RenderTexture)Field(owner, "right") };
        if (scheduled == 0) originalEyes = eyes;
        foreach (var eye in eyes)
        {
            if (!eye || !eye.IsCreated() || eye.width != 256 || eye.height != (replacedOwner ? 320 : 256))
                throw new InvalidOperationException("Wrong resize target dimensions");
            if (replacedOwner && (ReferenceEquals(eye, originalEyes[0]) || ReferenceEquals(eye, originalEyes[1])))
                throw new InvalidOperationException("Retired eye reused");
        }
    }

    void Fail(Exception ex)
    {
        if (failure == null)
        {
            failure = ex.GetBaseException().ToString();
            if (owner != null && !stopping)
            {
                try
                {
                    Debug.Log("OPENXR_PROBE_BEFORE_DRAIN " + Status());
                    var describe = (Describe)Marshal.GetDelegateForFunctionPointer(
                        GetProcAddress(module, "ProbeDescribe"), typeof(Describe));
                    foreach (string name in new[] { "left", "right" })
                    {
                        var texture = (RenderTexture)Field(owner, name);
                        if (!texture || !texture.IsCreated()) continue;
                        var d = new uint[11];
                        describe(texture.GetNativeTexturePtr(), d);
                        Debug.Log("OPENXR_PROBE_SOURCE " + name + " size=" + d[0] + "x" + d[1] +
                            " mips=" + d[2] + " array=" + d[3] + " format=" + d[4] + " samples=" +
                            d[5] + "/" + d[6] + " usage=" + d[7] + " bind=" + d[8] +
                            " cpu=" + d[9] + " misc=" + d[10]);
                    }
                }
                catch (Exception diagnostic) { Debug.LogWarning(diagnostic.Message); }
            }
        }
        stopping = true;
    }

    void ObserveRefusal()
    {
        if (!injector || !injector.isActiveAndEnabled || !ReferenceEquals(owner, Field(injector, "openXR")) ||
            (bool)Field(injector, "restartedXR") || Field(injector, "system") != null ||
            (bool)Field(injector, "runtimeReady") || GetModuleHandle("openvr_api.dll") != IntPtr.Zero ||
            GetModuleHandle("UnityVRRenderBridge.dll") != IntPtr.Zero)
            throw new InvalidOperationException("Lost isolation during refusal");
        stopping = OpenXRProbeRefusal.Complete(overlap,
            (ulong)owner.GetType().GetProperty("Submitted", Instance).GetValue(owner, null),
            (bool)Field(injector, "stopXR"),
            (bool)owner.GetType().GetProperty("Drained", Instance).GetValue(owner, null),
            Field(owner, "left") != null || Field(owner, "right") != null);
    }

    void LateUpdate()
    {
        if (done) return;
        if (!stopping)
        {
            try
            {
                if (++passes > 360) throw new TimeoutException("Missing completed projections");
                if (scheduled == 8) ObserveClipRefusal();
                if (stopping) return;
                if (loss != null) { ObserveLoss(); return; }
                if (refused) { ObserveRefusal(); return; }
                if (overlap && scheduled == 1) { ObserveRefusal(); return; }
                if (scheduled < (resize != null && !replacedOwner ? 4UL : TargetPairs))
                {
                    // Give each scheduled pair a distinct position. A delayed copy
                    // of a previous pair must fail even with correct frame metadata.
                    marker.transform.position = new Vector3(((int)(scheduled % 8) * 4 - 14) * .4f / 128, 0, .4f);
                    // The injector has already issued this pass. WARP readback
                    // can outlast many desktop updates. Fence startup ticks too,
                    // without pumping the owner or extending the pass budget.
                    if (matchedDepth) SynchronizeRenderThread();
                    if (ObserveSubmission())
                    {
                        var frame = owner.GetType().GetProperty("LastScheduled", Instance).GetValue(owner, null);
                        var time = checked((ulong)(long)Field(frame, "DisplayTime"));
                        var number = (ulong)Field(frame, "Number");
                        if (time <= lastTime || number <= lastFrame)
                            throw new InvalidOperationException("Stale prediction");
                        if (matchedDepth)
                        {
                            var completion = Status();
                            if (completion == null) throw new InvalidOperationException("Depth host still busy after synchronization");
                            OpenXRDepthProgress.Check(scheduled + 1, number, time,
                                (int)Field(completion, "Tick"), (ulong)Field(completion, "Finished"),
                                Field(completion, "LastOutcome").ToString(), Field(completion, "State").ToString());
                            Debug.Log("OPENXR_PROBE_DEPTH_PAIR pair=" + (scheduled + 1) + " frame=" + number +
                                " time=" + time + " pass=" + passes);
                        }
                        if (sleep != null)
                        {
                            ulong current = (ulong)Field(frame, "Generation");
                            OpenXRSleepProgress.Check(scheduled + 1, current, number, time);
                            string eyes = null;
                            CheckSleepEyes(scheduled + 1, ref eyes);
                            generation = current;
                            Debug.Log("OPENXR_PROBE_SLEEP_PAIR pair=" + (scheduled + 1) + " generation=" +
                                current + " frame=" + number + " time=" + time + eyes);
                        }
                        else if (focus != null)
                        {
                            // Restart adds two no-session ticks and two more empty periods.
                            bool replaced = restart != null && scheduled >= 5;
                            ulong period = scheduled + (replaced ? 4UL : scheduled < 5 ? 1UL : 2UL);
                            ulong current = (ulong)Field(frame, "Generation");
                            if (scheduled == 0) generation = current;
                            if (replaced) resumedGeneration = current;
                            if (current == 0 || current != (replaced ? generation + 1 : generation) ||
                                number != period + (replaced ? 3UL : 1UL) || time != period * 11111111UL)
                                throw new InvalidOperationException("Focus cycle frame identity mismatch");
                        }
                        if (resize != null) CheckResizeFrame(frame, number, time);
                        if (local != null)
                        {
                            ulong expected = scheduled == 0 ? 1UL : 2UL;
                            ulong period = scheduled + (scheduled == 0 ? 1UL : 2UL);
                            if ((ulong)Field(frame, "Generation") != expected ||
                                (ulong)Field(owner, "calibratedGeneration") != expected ||
                                number != period + 1 || time != period * 11111111UL)
                                throw new InvalidOperationException("LOCAL frame or calibration identity mismatch");
                            Debug.Log("OPENXR_PROBE_LOCAL_PAIR generation=" + expected + " frame=" + number + " time=" + time);
                        }
                        lastTime = time;
                        lastFrame = number;
                        ++scheduled;
                        if (localPlayer != null) localPlayer(scheduled, (ulong)Field(frame, "Generation"), number, time,
                            (RenderTexture)Field(owner, "left"), (RenderTexture)Field(owner, "right"));
                        if (edgeOcclusion) edgeOcclusion.VerifyPair(scheduled, number, time);
                        if (injected)
                        {
                            if (scheduled == TargetPairs) FinishInjected();
                            else marker.transform.position = new Vector3(((int)(scheduled % 8) * 4 - 14) * .4f / 128, 0, .4f);
                        }
                    }
                    return;
                }
                // Do not stop while the last completion is still in Unity's queue.
                var status = Status();
                if (status == null) return;
                if (Field(status, "State").ToString() == "Failed")
                    throw new InvalidOperationException("Native frame failure " + Field(status, "LastOutcome"));
                stopping = (ulong)Field(status, "Finished") == lastFrame &&
                    Field(status, "LastOutcome").ToString() == "Submitted";
            }
            catch (Exception ex) { Fail(ex); }
            return;
        }
        try
        {
            if (injected && injector && injector.enabled) injector.enabled = false;
            if (!injected && owner != null && !(bool)drain.Invoke(owner, null))
            {
                if (++drains < 120) return;
                throw new TimeoutException("Render owner did not drain");
            }
            if (owner != null)
            {
                var final = Status();
                if (final != null)
                    Debug.Log((resize != null && !replacedOwner ? "OPENXR_PROBE_RETIRED " : "OPENXR_PROBE_CLEANUP ") +
                        final + " color=" + Field(final, "DestroyColor") +
                        " space=" + Field(final, "DestroySpace") + " session=" + Field(final, "DestroySession") +
                        " instance=" + Field(final, "DestroyInstance"));
            }
            exclusive = false;
            if (bootstrap) { bootstrap.Release(); Destroy(bootstrap); }
            if (failure == null)
            {
                ulong submitted, valid, time;
                int error;
                var status = Status();
                if (status == null || Field(status, "State").ToString() != "Drained" ||
                    (int)Field(status, "Failure") != (refused ? -26 : int.MinValue))
                    throw new InvalidOperationException("Missing clean drain");
                if (refused && ((int)Field(status, "Stage") != 15 || (ulong)Field(status, "Generation") != 0 ||
                    (int)Field(status, "Tick") != 1 || (ulong)Field(status, "Finished") != 0 ||
                    Field(status, "RequiredRestart").ToString() != "Session"))
                    throw new InvalidOperationException("Wrong refusal " + status);
                if (overlap && ((int)Field(status, "Stage") != 13 || (ulong)Field(status, "Generation") != 0 ||
                    (int)Field(status, "Tick") != 3 || (ulong)Field(status, "Finished") != 2 ||
                    Field(status, "RequiredRestart").ToString() != "Session"))
                    throw new InvalidOperationException("Wrong LOCAL overlap retirement " + status);
                foreach (var name in new[] { "DestroyColor", "DestroySpace", "DestroySession", "DestroyInstance" })
                    if ((int)Field(status, name) != (refused && (name == "DestroyColor" || name == "DestroySpace")
                        ? int.MinValue : 0)) throw new InvalidOperationException(name + " failed");
                if (pixels(out submitted, out valid, out time, out error) != 1 || error != 0 ||
                    submitted != scheduled || valid != submitted || time != lastTime || !desktop || !desktop.enabled ||
                    desktop.targetTexture || desktop.transform.position != Vector3.zero ||
                    desktop.transform.rotation != Quaternion.identity)
                    throw new InvalidOperationException("Invalid stereo evidence or restoration " +
                        submitted + "/" + valid + " time=" + time + " failure=" + error);
                if (actionCounts != null)
                {
                    var route = owner.GetType().GetProperty("ActionRoute", Instance).GetValue(owner, null);
                    var receipts = (string[])route.GetType().GetProperty("Receipts", Instance).GetValue(route, null);
                    if (localPlayer != null)
                    {
                        if (receipts.Length != 0) throw new InvalidOperationException("Mixed action recipients");
                        localPlayer(0, 0, 0, 0, null, null);
                    }
                    foreach (var line in receipts)
                        Debug.Log("OPENXR_ACTION " + line);
                    uint syncs, poses, spaces;
                    if (!injected || actionCounts(out syncs, out poses, out spaces) != 1 ||
                        syncs != TargetPairs + 1 || poses != 4 * (TargetPairs + 1) || spaces != 4)
                        throw new InvalidOperationException("Action lifecycle mismatch");
                    Debug.Log("OPENXR_ACTION native syncs=" + syncs + " poses=" + poses + " spaces=" + spaces);
                    if (readBinding != null)
                    {
                        var selection = Field(injector, "actionSelection");
                        Debug.Log("OPENXR_BINDING game=" + Field(selection, "GameId") + " touch=" +
                            Field(selection, "Touch") + " index=" + Field(selection, "Index"));
                        for (uint row = 0; row < 24; ++row)
                        {
                            var path = Marshal.PtrToStringAnsi(readBinding(row));
                            if (String.IsNullOrEmpty(path)) throw new InvalidOperationException("Missing suggested binding");
                            Debug.Log("OPENXR_BINDING row=" + row + " path=" + path);
                        }
                    }
                }
                if (color != null)
                {
                    uint selected, left, right;
                    if (color(out selected, out left, out right) != 1 || selected != (refused ? 0u : offer) ||
                        valid != (refused ? 0UL : 8UL) || QualitySettings.activeColorSpace.ToString() != activeSpace)
                        throw new InvalidOperationException("Inconsistent color receipt");
                    Debug.Log("OPENXR_PROBE_COLOR space=" + activeSpace + " offer=" + offer + " selected=" +
                        selected + " left=" + left.ToString("X8") + " right=" + right.ToString("X8") + " openvr=absent");
                }
                if (local != null)
                {
                    uint events, empty;
                    if (local(out events, out empty) != 1 || events != (overlap ? 2u : 1u) ||
                        empty != (overlap ? 0u : 1u) || valid != (overlap ? 1UL : 8UL))
                        throw new InvalidOperationException("Wrong LOCAL boundary receipt");
                    Debug.Log("OPENXR_PROBE_LOCAL events=" + events + " empty=" + empty + " pairs=" + valid);
                }
                if (resize != null)
                {
                    if ((int)Field(status, "Tick") != 6 || (ulong)Field(status, "Finished") != 6 ||
                        Field(status, "LastOutcome").ToString() != "Skipped" ||
                        Field(status, "RequiredRestart").ToString() != "None")
                        throw new InvalidOperationException("Unexpected resize drain");
                    if (!replacedOwner)
                    {
                        foreach (var old in originalEyes)
                            if (old && old.IsCreated()) throw new InvalidOperationException("Old target still live");
                        if (resize() != 1) throw new InvalidOperationException("Resize fixture refused");
                        replacedOwner = true;
                        lastFrame = 0;
                        owner = null;
                        CreateOwner();
                        stopping = false;
                        return;
                    }
                    Debug.Log("OPENXR_PROBE_RESIZE first=256x256 second=256x320 generations=1,2 pairs=4,4");
                }
                if (focus != null)
                {
                    uint visible, empty, resumed;
                    if (focus(out visible, out empty, out resumed) != 1 ||
                        visible != 2 || empty != (sleep != null ? 4 : restart == null ? 1 : 3) || resumed != 2)
                        throw new InvalidOperationException("Missing focus transition evidence");
                    string summary = " visible=" + visible + " empty=" + empty +
                        " resumed=" + resumed + " generation=" + generation;
                    if (sleep != null)
                    {
                        uint begins, ends, invalid;
                        if (sleep(out begins, out ends, out invalid) != 1 || begins != 1 || ends != 0 || invalid != 1 ||
                            (int)Field(status, "Tick") != 15 || (ulong)Field(status, "Finished") != 15 ||
                            Field(status, "LastOutcome").ToString() != "Skipped")
                            throw new InvalidOperationException("Unexpected sleep session or wake drain");
                        string eyes = null;
                        FinishSleepEyes(ref eyes);
                        Debug.Log("OPENXR_PROBE_SLEEP" + summary + " begins=" + begins + " ends=" + ends +
                            " invalid=" + invalid + eyes);
                    }
                    else if (restart == null) Debug.Log("OPENXR_PROBE_FOCUS" + summary);
                    else
                    {
                        uint begins, ends;
                        if (restart(out begins, out ends) != 1 || begins != 2 || ends != 1)
                            throw new InvalidOperationException("Missing session restart evidence");
                        Debug.Log("OPENXR_PROBE_RESTART" + summary + " next=" + resumedGeneration +
                            " begins=" + begins + " ends=" + ends);
                    }
                }
                Debug.Log("OPENXR_PROBE_OK pairs=" + valid + " time=" + time + " passes=" + passes);
            }
        }
        catch (Exception ex)
        {
            if (failure != null) Debug.LogError("OPENXR_PROBE_CLEANUP_FAILED " + ex.GetBaseException());
            Fail(ex);
        }
        StopSleepEyes();
        if (!exclusive && module != IntPtr.Zero && !FreeLibrary(module) && failure == null)
            failure = "Could not release the probe loader";
        try { CloseJitter(); }
        catch (Exception cleanup) { Fail(cleanup); }
        done = true;
        if (failure != null) Debug.LogError("OPENXR_PROBE_FAILED " + failure);
        Application.Quit(failure == null ? 0 : 1);
    }
}

internal static class OpenXRSleepProgress
{
    internal static void Check(ulong pair, ulong generation, ulong frame, ulong time)
    {
        // Four non-rendering periods and one invalid wake locate, no session replacement.
        ulong period = pair <= 5 ? pair : pair + 5;
        if (pair < 1 || pair > 8 || generation != 1 || frame != period + 1 ||
            time != period * 11111111UL + (pair <= 5 ? 0UL : 5000000000UL))
            throw new InvalidOperationException("Sleep pair identity mismatch");
    }
}

internal static class OpenXRDepthProgress
{
    internal static void Check(ulong pair, ulong frame, ulong time, int tick, ulong finished, string outcome, string state)
    {
        // Tick 1 starts the session. The submit buffer ends with the next
        // prediction, which remains outstanding until the next pair or stop.
        if (pair < 1 || pair > 8 || frame != pair + 1 || time != pair * 11111111UL ||
            tick != (int)pair + 2 || finished != frame || outcome != "Submitted" || state != "Running")
            throw new InvalidOperationException("Depth completion mismatch for pair " + pair +
                " frame=" + frame + " time=" + time + " tick=" + tick + " finished=" + finished +
                " outcome=" + outcome + " state=" + state);
    }
}

internal static class OpenXRProbeRefusal
{
    internal static bool Complete(bool overlap, ulong submitted, bool stopped, bool drained, bool eyesLive)
    {
        if (submitted != (overlap ? 1UL : 0UL) || (!overlap && eyesLive))
            throw new InvalidOperationException("Unexpected work during refusal");
        if (!stopped || !drained) return false;
        if (eyesLive) throw new InvalidOperationException("Eye lease survived refusal drain");
        return true;
    }
}
