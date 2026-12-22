using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Ugevr;
using Scheduler = Ugevr.UnityD3D12Scheduler;

public sealed class FixtureEntry : MonoBehaviour
{
    [SerializeField] bool builtForIl2Cpp;
    public void ConfigureBackend(bool il2cpp) { builtForIl2Cpp = il2cpp; }

    bool finished, pattern;
    Stopwatch deadline;
    string evidence;
    UnityD3D12FixtureTextures textures;
    Scheduler.Frame frame;
#if UGEVR_FIXTURE_SCENE
    SceneEntry scene;
#endif

    void Awake()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            pattern = Array.IndexOf(args, "-ugevr-d3d12-pattern") >= 0;
            bool allocation = Array.IndexOf(args, "-ugevr-d3d12-allocate") >= 0;
            bool openVrScene = Array.IndexOf(args, "-ugevr-d3d12-openvr-scene") >= 0;
#if !UGEVR_FIXTURE_SCENE
            if (openVrScene) throw new InvalidOperationException("Scene fixture was not built");
#endif
            if (Array.IndexOf(args, "-ugevr-d3d12-openvr") >= 0 ||
                (pattern ? 1 : 0) + (allocation ? 1 : 0) + (openVrScene ? 1 : 0) != 1)
            {
                End("REFUSED peer and consumer retirement are unverified or fixture mode is ambiguous", 2);
                return;
            }
            if (Application.unityVersion != "6000.0.64f1")
                throw new InvalidOperationException("Unexpected Unity version: " + Application.unityVersion);
            if (Application.isEditor || IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer)
                throw new InvalidOperationException("Expected a Win64 player");
            if (GraphicsSettings.currentRenderPipeline != null)
                throw new InvalidOperationException("Expected Built-in rendering");
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                throw new InvalidOperationException("Unexpected graphics device: " + SystemInfo.graphicsDeviceType);
            FixtureBackend.Verify(builtForIl2Cpp);
#if UGEVR_FIXTURE_SCENE
            if (openVrScene) scene = new SceneEntry(args);
#endif
            if (pattern) evidence = Output(args);
            UnityD3D12OpenVRFixtureHost.EnrollIssuer();
            deadline = Stopwatch.StartNew();
        }
        catch (Exception error) { End("REFUSED " + error.GetType().Name + " " + error.Message, 2); }
    }

    static string Output(string[] args)
    {
        const string option = "-ugevr-pattern-output";
        int index = Array.IndexOf(args, option);
        if (index < 0 || index + 1 >= args.Length || index != Array.LastIndexOf(args, option))
            throw new ArgumentException("Expected one private pattern output directory");
        string path = args[index + 1];
        if (!Path.IsPathRooted(path) || Path.GetFullPath(path) != path ||
            !String.Equals(Path.GetPathRoot(path), @"X:\", StringComparison.OrdinalIgnoreCase) ||
            Directory.Exists(path) || File.Exists(path))
            throw new ArgumentException("Expected fresh absolute X: pattern output");
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Expected existing ordinary output parents");
        Directory.CreateDirectory(path);
        return path;
    }

    void Update()
    {
        if (finished) return;
#if UGEVR_FIXTURE_SCENE
        if (scene != null)
        {
            try
            {
                string result = scene.Step();
                if (result != null) End(result, 0);
            }
            catch (Exception error)
            {
                bool closed;
                try { closed = scene.CloseAfterFailure(); }
                catch (Exception) { closed = false; }
                if (closed) End("SCENE_REFUSED " + error.Message, 2);
                else
                {
                    finished = true;
                    UnityEngine.Debug.LogError("UGEVR_D3D12_FIXTURE SCENE_HELD " + error.Message);
                }
            }
            return;
        }
#endif
        try
        {
            if (deadline.Elapsed.TotalSeconds >= 15)
                throw new TimeoutException("v7 producer activation or readback deadline");
            var status = Scheduler.Read();
            if (textures == null)
            {
                if (status.Generation == 0 || status.Result != Scheduler.Result.Ready) return;
                textures = UnityD3D12FixtureTextures.Allocate(status.Generation);
                if (textures == null) throw new InvalidOperationException("Missing v7 allocation receipt");
                if (!pattern)
                {
                    Drain();
                    End("ALLOCATION_ONLY four 64x64 RGBA8 ALLOW_RENDER_TARGET inputs=RENDER_TARGET outputs=COPY_SOURCE; OpenVR uncalled", 0);
                    return;
                }
                frame = new Scheduler.Frame { Generation = status.Generation, Number = 17, Revision = 1 };
                if (!textures.Probe(frame)) throw new InvalidOperationException("Pattern ticket refused");
                return;
            }
            if (status.Generation != frame.Generation)
                throw new InvalidOperationException("Producer generation changed");
            if (status.Outstanding) return;
            if (status.InFlight)
            {
                if (!Scheduler.Poll()) throw new InvalidOperationException("Producer poll refused");
                return;
            }
            if (status.Result != Scheduler.Result.Complete)
                throw new InvalidOperationException("Producer pattern failed: " + status.Result);

            var left = new byte[64 * 64 * 4];
            var right = new byte[left.Length];
            ulong expected, observed;
            if (!Scheduler.UgevrD3D12ReadPattern(ref frame, left, right, (uint)left.Length, out expected, out observed) ||
                expected == 0 || observed < expected)
                throw new InvalidOperationException("Readback did not meet the submitted fence");
            Drain();
            Write("left.rgba", left);
            Write("right.rgba", right);
            string receipt = String.Format(CultureInfo.InvariantCulture,
                "{{\"generation\":{0},\"frame\":{1},\"revision\":{2},\"fence\":{3},\"completed\":{4},\"drained\":true}}\n",
                frame.Generation, frame.Number, frame.Revision, expected, observed);
            Write("producer.json", System.Text.Encoding.UTF8.GetBytes(receipt));
            End("PATTERN_ONLY two raw RGBA8 eyes after Unity v7 producer fence; OpenVR uncalled", 0);
        }
        catch (Exception error)
        {
            if (textures != null)
            {
                try { Drain(); }
                catch (Exception) { /* Preserve custody through process teardown. */ }
            }
            End("REFUSED " + error.GetType().Name + " " + error.Message, 2);
        }
    }

    void Drain()
    {
        if (!Scheduler.TryDrain(true))
            throw new InvalidOperationException("Renderer shutdown evidence unavailable");
        textures.Dispose();
        textures = null;
    }

    void Write(string name, byte[] data)
    {
        using (var file = new FileStream(Path.Combine(evidence, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            file.Write(data, 0, data.Length);
    }

    void End(string message, int code)
    {
        finished = true;
        UnityEngine.Debug.Log("UGEVR_D3D12_FIXTURE " + message);
        Application.Quit(code);
    }
}
