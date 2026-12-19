using System;
using System.Globalization;
using System.IO;
using BepInEx;
using UnityEngine;
using Ugevr;
using Valve.VR;

[BepInPlugin("dev.codex.ugevr.panelvalidation", "UGEVR panel validation", "1.0.0")]
[BepInDependency("dev.codex.unityvrinjector")]
public sealed class PanelValidationHost : BaseUnityPlugin
{
    string scenario, evidence;
    Injector injector;
    ReadControlledPanelPointer reader;
    RigidPose opening, latest;
    Position hoverPosition;
    ulong generation, frame;
    int samples, receipts, stage;
    float started, stageAt;
    bool accepted, finished;
    Texture2D liveTexture;
    Material liveMaterial;
    int terminalSamples;
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static string N(double x) { return x.ToString("R", Invariant); }
    static string P(Position p) { return N(p.X)+","+N(p.Y)+","+N(p.Z); }
    static string Q(Orientation q) { return N(q.X)+","+N(q.Y)+","+N(q.Z)+","+N(q.W); }

    void Start()
    {
        scenario = Environment.GetEnvironmentVariable("UGEVR_PANEL_VALIDATION");
        if (String.IsNullOrEmpty(scenario)) { enabled = false; return; }
        if (scenario != "off" && scenario != "recenter" && scenario != "close" &&
            scenario != "loss" && scenario != "epoch") { Fail("scenario"); return; }
        evidence = Path.Combine(Paths.GameRootPath, "UnityVR-evidence");
        Directory.CreateDirectory(evidence);
        if (Directory.GetFiles(evidence, "capture-*.json").Length != 0 || File.Exists(RequestPath))
        { Fail("dirty evidence directory"); return; }
        injector = FindObjectOfType<Injector>();
        reader = Read;
        started = Time.realtimeSinceStartup;
        Debug.Log("PANEL_START " + scenario + " " + Application.unityVersion + " " + SystemInfo.graphicsDeviceType);
    }

    string RequestPath { get { return Path.Combine(evidence, "capture-request"); } }
    void Request() { File.WriteAllText(RequestPath, ""); }
    void Fail(string reason)
    {
        finished = true;
        Debug.LogError("PANEL_FAIL " + reason);
        Application.Quit(2);
    }

    void Update()
    {
        if (finished) return;
        float now = Time.realtimeSinceStartup;
        if (now - started > 55) { Fail("deadline stage="+stage+" samples="+samples+" receipts="+receipts); return; }
        if (!injector) { Fail("injector missing"); return; }
        if (stage == 0)
        {
            // A baseline receipt establishes a rendering route even in the default-off trial.
            Request();
            stage = 1;
            return;
        }
        receipts = Directory.GetFiles(evidence, "capture-*.json").Length;
        if (stage == 1 && receipts == 1)
        {
            accepted = injector.OpenControlledPanel(reader);
            Debug.Log("PANEL_OPEN " + accepted);
            if (accepted != (scenario != "off")) { Fail("admission"); return; }
            if (accepted)
            {
                bool duplicate = injector.OpenControlledPanel(reader);
                Debug.Log("PANEL_DUPLICATE "+duplicate);
                if (duplicate) { Fail("duplicate admission"); return; }
            }
            stage = accepted ? 2 : 4;
            stageAt = now;
            if (!accepted) Request();
        }
        else if (stage == 2 && receipts == 2)
        {
            if (scenario == "recenter")
            {
                if (!motionRequested)
                {
                    Debug.Log("PANEL_MOVE translate head 4-15 cm sideways");
                    motionRequested = true;
                }
                var delta = latest.Position - hoverPosition;
                if (Math.Abs(delta.X - .08) > .02 || Math.Abs(delta.Y) > .01 || Math.Abs(delta.Z) > .01) return;
            }
            // The callback captures the first pressed sample on the next frame.
            stage = 3;
        }
        else if (stage == 3 && receipts == 3)
        {
            foreach (var texture in Resources.FindObjectsOfTypeAll<Texture2D>())
                if (texture.name == "UGEVR Recenter panel") liveTexture = texture;
            foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                if (liveTexture && material.mainTexture == liveTexture) liveMaterial = material;
            if (!liveTexture || !liveMaterial) { Fail("pressed resources missing"); return; }
            stage = 4;
            stageAt = now;
        }
        else if (stage == 4 && !accepted && receipts == 2)
        {
            CheckResources();
        }
        else if (stage == 4 && accepted && receipts == 4 && now - stageAt > .3f)
        {
            CheckResources();
        }
        else if (stage == 5 && now - stageAt > 1)
        {
            if (samples != terminalSamples) { Fail("callback after cleanup"); return; }
            finished = true;
            Debug.Log("PANEL_EXIT");
            Application.Quit(0);
        }
    }

    void CheckResources()
    {
        int textures = 0, materials = 0;
        foreach (var texture in Resources.FindObjectsOfTypeAll<Texture2D>())
            if (texture.name == "UGEVR Recenter panel") ++textures;
        foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
            if (material.mainTexture && material.mainTexture.name == "UGEVR Recenter panel") ++materials;
        Debug.Log("PANEL_CLEANUP samples="+samples+" textures="+textures+" materials="+materials);
        if (textures != 0 || materials != 0 || liveTexture || liveMaterial || samples != terminalSamples)
        { Fail("retained resources or unsolicited callback"); return; }
        // Use the normal injector drain on application quit. Keep submitting until then.
        stage = 5;
        stageAt = Time.realtimeSinceStartup;
    }

    ControlledPanelPointer Read(ulong g, ulong f, RigidPose head)
    {
        ++samples;
        latest = head;
        generation = g;
        frame = f;
        if (samples == 1) opening = head;
        var aim = opening;
        if (scenario == "close") aim.Position += opening.Rotation.Rotate(new Position(.2,0,0));
        bool down = stage == 3;
        string capture = null;
        if (stage == 2 && samples == 3) { capture = "hover"; hoverPosition = head.Position; }
        if (stage == 3 && receipts == 2 && !pressed) { pressed = true; capture = "pressed"; }
        if (stage == 4 && !terminal) { terminal = true; terminalSamples = samples; capture = "terminal"; }
        if (capture != null)
        {
            Debug.Log("PANEL_SAMPLE "+capture+" "+generation+" "+frame+" "+P(opening.Position)+" "+
                Q(opening.Rotation)+" "+P(latest.Position)+" "+Q(latest.Rotation));
            if (capture != "terminal")
            {
                Optics(0);
                Optics(1);
            }
            Request();
        }
        return new ControlledPanelPointer { Generation=g, Frame=f, Source=1,
            OriginEpoch=stage==4 && scenario=="epoch" ? 2 : 1, Aim=aim,
            Down=down, Exclusive=stage!=4 || scenario!="loss" };
    }

    bool pressed, terminal, motionRequested;
    void Optics(int eye)
    {
        var vr = OpenVR.System;
        var side = (EVREye)eye;
        float l=0,r=0,t=0,b=0;
        vr.GetProjectionRaw(side,ref l,ref r,ref t,ref b);
        var m = vr.GetEyeToHeadTransform(side);
        Debug.Log("PANEL_OPTICS "+generation+" "+frame+" "+eye+" "+N(l)+","+N(r)+","+N(t)+","+N(b)+" "+
            N(m.m0)+","+N(m.m1)+","+N(m.m2)+","+N(m.m3)+","+N(m.m4)+","+N(m.m5)+","+
            N(m.m6)+","+N(m.m7)+","+N(m.m8)+","+N(m.m9)+","+N(m.m10)+","+N(m.m11));
    }
}
