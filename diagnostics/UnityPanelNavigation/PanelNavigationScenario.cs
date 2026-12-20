using System;
using System.Collections;
using System.IO;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class PanelNavigationScenario : MonoBehaviour
{
    const int Width = 800, Height = 600;
    public Shader PanelShader;
    public Shader HudBlendShader;
    public Shader CaptureCoverageShader;
    readonly RecenterPanel panel = new RecenterPanel();
    readonly RigidPose head = new RigidPose(new Position(0, 0, 0), Orientation.Identity);
    ControlledPanelPlacement applied, preview;
    RecenterPanelStereo panelDrawer;
    RenderTexture[] eyes;
    Texture2D readback;
    Action checkDisplayCleanup;
    Action checkImguiCleanup;
    string output;
    long frame;
    int imguiPaints;

    void OnGUI()
    {
        if (Event.current.type!=EventType.Repaint) return;
        Color previous=GUI.color;
        try
        {
            GUI.color=Color.blue;
            GUI.DrawTexture(new Rect(16,16,48,48),Texture2D.whiteTexture);
            imguiPaints++;
        }
        finally { GUI.color=previous; }
    }

    IEnumerator Start()
    {
        // Observe a real desktop IMGUI repaint before any manual eye render.
        for (int i=0;i<4 && imguiPaints==0;i++) yield return null;
        bool captured = false;
        try { Capture(); captured = true; }
        catch (Exception error) { Debug.LogException(error); Application.Quit(1); }
        finally { Release(); }
        if (!captured) yield break;
        yield return null;
        try
        {
            if (checkImguiCleanup != null)
            {
                checkImguiCleanup();
                CheckModules();
                File.WriteAllText(Path.Combine(output, "released.txt"), "released\n");
                Application.Quit(0);
                yield break;
            }
            if (readback || Array.Exists(eyes, eye => eye))
                throw new InvalidOperationException("Fixture render targets survived teardown.");
            checkDisplayCleanup();
            foreach (var texture in Resources.FindObjectsOfTypeAll<Texture2D>())
                if (texture.name == "UGEVR Recenter panel")
                    throw new InvalidOperationException("Panel texture survived teardown.");
            File.WriteAllText(Path.Combine(output, "released.txt"), "released\n");
            Application.Quit(0);
        }
        catch (Exception error) { Debug.LogException(error); Application.Quit(1); }
    }

    void Capture()
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
            QualitySettings.activeColorSpace != ColorSpace.Gamma || !PanelShader || !PanelShader.isSupported)
            throw new InvalidOperationException("Expected the isolated Gamma D3D11 fixture.");
        string[] args = Environment.GetCommandLineArgs();
        if (UnityEngine.XR.XRSettings.enabled || UnityEngine.XR.XRSettings.isDeviceActive ||
            Array.Exists(args, arg => string.Equals(arg, "-vrmode", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("XR must be disabled.");
        CheckModules();
        int index = Array.IndexOf(args, "-panelEvidence");
        if (index < 0 || index + 1 >= args.Length || index != Array.LastIndexOf(args, "-panelEvidence") ||
            !Path.IsPathRooted(args[index + 1]) || Directory.Exists(args[index + 1]))
            throw new InvalidOperationException("Supply one fresh absolute -panelEvidence directory.");
        Directory.CreateDirectory(args[index + 1]);
        output = args[index + 1];
        if (Array.IndexOf(args, "-cooperativeImgui") >= 0)
        {
            checkImguiCleanup = CooperativeImguiScenario.Run(CaptureCoverageShader, output, () => imguiPaints);
            return;
        }
        panelDrawer = new RecenterPanelStereo();
        eyes = new RenderTexture[2];
        for (int i = 0; i < eyes.Length; i++)
        {
            eyes[i] = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            if (!eyes[i].Create()) throw new InvalidOperationException("Eye target unavailable.");
        }
        readback = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        var optics = new StereoOptics(new Valve.VR.CVRSystem());
        using (var trace = new StreamWriter(Path.Combine(output, "trace.txt")))
        {
            Snapshot(trace, optics, "baseline", PanelAction.None);
            Open();
            Step(trace, optics, "opening-held", ControlledPanelNavigation.Right);
            Step(trace, optics, "first-neutral", ControlledPanelNavigation.None);
            Step(trace, optics, "focus-follow", ControlledPanelNavigation.Right);
            Step(trace, optics, "held-follow", ControlledPanelNavigation.Right);
            Step(trace, optics, "before-preview", ControlledPanelNavigation.None);
            Step(trace, optics, "preview-follow", ControlledPanelNavigation.Submit);
            Step(trace, optics, "before-back", ControlledPanelNavigation.None);
            Step(trace, optics, "back", ControlledPanelNavigation.Back);

            Open();
            Step(trace, optics, "restart-neutral", ControlledPanelNavigation.None);
            Step(trace, optics, "restart-right", ControlledPanelNavigation.Right);
            Step(trace, optics, "restart-release", ControlledPanelNavigation.None);
            Step(trace, optics, "restart-preview", ControlledPanelNavigation.Submit);
            Step(trace, optics, "source-loss", ControlledPanelNavigation.Submit, 2);

            Open();
            Step(trace, optics, "reopen-held", ControlledPanelNavigation.Submit);
            Step(trace, optics, "apply-neutral", ControlledPanelNavigation.None);
            Step(trace, optics, "apply-right", ControlledPanelNavigation.Right);
            Step(trace, optics, "apply-release-right", ControlledPanelNavigation.None);
            Step(trace, optics, "apply-preview", ControlledPanelNavigation.Submit);
            Step(trace, optics, "apply-release-preview", ControlledPanelNavigation.None);
            Step(trace, optics, "apply-down", ControlledPanelNavigation.Down);
            Step(trace, optics, "apply-release-down", ControlledPanelNavigation.None);
            Step(trace, optics, "apply-left", ControlledPanelNavigation.Left);
            Step(trace, optics, "apply-release-left", ControlledPanelNavigation.None);
            Step(trace, optics, "apply", ControlledPanelNavigation.Submit);
            Open();
            Snapshot(trace, optics, "committed-focus", PanelAction.None);
        }
        Injector.RunOwnedPlacement(eyes, head, output, CapturePair);
        checkDisplayCleanup=FlatDisplayScenario.Run(eyes,PanelShader,HudBlendShader,CaptureCoverageShader,output,() => imguiPaints);
        CheckModules();
    }

    static void CheckModules()
    {
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
        {
            foreach (System.Diagnostics.ProcessModule module in process.Modules)
            {
                string name = module.ModuleName.ToLowerInvariant();
                if (name.Contains("openvr") || name.Contains("openxr") || name.StartsWith("vrclient"))
                    throw new InvalidOperationException("Unexpected XR module: " + module.ModuleName);
            }
        }
    }

    void Open()
    {
        RigidPose anchor;
        if (!RecenterPanel.TryPlace(head, 1, out anchor) || !panel.OpenAt(1, 1, frame, anchor, editingPlacement: true))
            throw new InvalidOperationException("Cannot open fixture panel.");
        preview = applied;
        panel.StartPlacementNavigation(applied);
    }

    void Step(StreamWriter trace, StereoOptics optics, string name, ControlledPanelNavigation input, long source = 1)
    {
        PanelAction action = panel.Navigate(1, source, ++frame, input, frame);
        if (action == PanelAction.PreviewFixed) preview = ControlledPanelPlacement.Fixed;
        if (action == PanelAction.PreviewFollow) preview = ControlledPanelPlacement.HeadFollow;
        if (action == PanelAction.Apply) applied = preview;
        if (!panel.Visible) preview = applied;
        Snapshot(trace, optics, name, action);
    }

    void Snapshot(StreamWriter trace, StereoOptics optics, string name, PanelAction action)
    {
        CapturePair(name, () =>
        {
            if (panel.Visible) panelDrawer.Draw(panel, head, optics, eyes, preview);
        });
        trace.WriteLine(string.Join(" ", name, panel.Hover.ToString(), preview.ToString(), applied.ToString(), action.ToString()));
    }

    void CapturePair(string name, Action draw)
    {
        var previous = RenderTexture.active;
        bool write = GL.sRGBWrite, invert = GL.invertCulling;
        try
        {
            for (int eye = 0; eye < eyes.Length; eye++)
            {
                RenderTexture.active = eyes[eye];
                GL.Clear(true, true, eye == 0 ? Color.red : Color.blue);
            }
            RenderTexture.active = previous;
            draw();
            if (RenderTexture.active != previous || GL.sRGBWrite != write || GL.invertCulling != invert)
                throw new InvalidOperationException("Panel draw changed caller GL state.");
            for (int eye = 0; eye < eyes.Length; eye++)
            {
                RenderTexture.active = eyes[eye];
                readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                File.WriteAllBytes(Path.Combine(output, name + "-" + eye + ".rgb"), readback.GetRawTextureData());
            }
        }
        finally { RenderTexture.active = previous; }
    }

    void Release()
    {
        panel.Close();
        if (panelDrawer != null) panelDrawer.Dispose();
        if (readback) Destroy(readback);
        if (eyes == null) return;
        foreach (var eye in eyes)
            if (eye) { eye.Release(); Destroy(eye); }
    }
}
