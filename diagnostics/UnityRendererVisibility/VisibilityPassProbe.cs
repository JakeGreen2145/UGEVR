using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Ugevr;

// Call explicitly from a disposable Unity-thread host. This source has no startup hook.
public sealed class VisibilityPassProbe
{
    const int Width = 160, Height = 120, Objects = 8, Receiver = 9;
    readonly string output;
    readonly Shader unlit;
    readonly Material sharedMaterial, secondSlotMaterial, receiverMaterial;
    readonly Camera left, right, shadow, additional;
    readonly Texture2D pixels;
    Light shadowLight;

    sealed class Rig
    {
        internal GameObject Root;
        internal MeshRenderer Body, Sibling;
    }

    VisibilityPassProbe(string output, Shader unlit, Shader lit)
    {
        this.output = output;
        this.unlit = unlit;
        sharedMaterial = new Material(lit) { color = Color.green };
        secondSlotMaterial = new Material(lit) { color = Color.cyan };
        receiverMaterial = new Material(lit) { color = Color.white };
        pixels = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        left = View("left", new Vector3(-.1f, 1, -8), Quaternion.identity, 1.5f, 1 << Objects, Color.black);
        right = View("right", new Vector3(.1f, 1, -8), Quaternion.identity, 1.5f, 1 << Objects, Color.blue);
        additional = View("additional", new Vector3(0, 1, -8), Quaternion.identity, 1.5f, 1 << Objects, Color.red);
        shadow = View("shadow", new Vector3(0, 8, 0), Quaternion.Euler(90, 0, 0), 3,
                      (1 << Objects) | (1 << Receiver), Color.black);
    }

    public static void Run(string emptyOutputDirectory, Shader unlit, Shader lit, string game, string build,
        Func<AuthoringVisibilityRecord> load, Action unsave)
    {
        Require(Directory.Exists(emptyOutputDirectory) &&
                Directory.GetFileSystemEntries(emptyOutputDirectory).Length == 0, "expected empty output directory");
        Require(unlit != null && unlit.name == "Unlit/Color" && unlit.isSupported &&
                lit != null && lit.name == "Standard" && lit.isSupported &&
                QualitySettings.activeColorSpace == ColorSpace.Gamma &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "expected gamma D3D11 fixture");
        new VisibilityPassProbe(emptyOutputDirectory, unlit, lit).CaptureSequence(game, build, load, unsave);
    }

    void CaptureSequence(string game, string build, Func<AuthoringVisibilityRecord> load, Action unsave)
    {
        // These settings are local to the disposable scene, never applied in a game.
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(.15f, .15f, .15f);
        RenderSettings.fog = false;
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowDistance = 20;
        QualitySettings.shadowCascades = 0;
        Require(UnityEngine.Object.FindObjectsOfType<Light>().Length == 0, "fixture owns the only light");
        shadowLight = new GameObject("Visibility shadow control").AddComponent<Light>();
        shadowLight.type = LightType.Directional;
        shadowLight.transform.rotation = Quaternion.LookRotation(new Vector3(2, -1, 0));
        shadowLight.intensity = 1;
        shadowLight.shadows = LightShadows.Hard;
        shadowLight.cullingMask = (1 << Objects) | (1 << Receiver);
        shadowLight.shadowBias = .02f;
        shadowLight.shadowNormalBias = 0;
        shadowLight.shadowNearPlane = .1f;
        var floor = Cube("Receiver", null, Receiver, new Vector3(0, -.05f, 0),
                         new Vector3(8, .1f, 6), receiverMaterial);
        floor.shadowCastingMode = ShadowCastingMode.Off;
        floor.receiveShadows = true;

        var old = CreateRig();
        var oldRoots = new[] { old.Root };
        var first = Enable(game, build, load);
        var oldOffer = Approve(first, oldRoots);
        ColorCapture(left, "baseline_left");
        ColorCapture(right, "baseline_right");
        Capture(shadow, "baseline_shadow", false);
        ColorCapture(additional, "baseline_additional");
        old.Body.shadowCastingMode = ShadowCastingMode.Off;
        try { Capture(shadow, "control_shadow_off", false); }
        finally { old.Body.shadowCastingMode = ShadowCastingMode.On; }
        Capture(shadow, "control_shadow_restored", false);
        VerifyOrdinary(old);

        var fresh = CreateRig();
        old.Root.SetActive(false);
        var roots = new[] { fresh.Root };
        Require(first.Render(roots, AuthoringVisibilityPass.EyeColor, Forbidden) ==
                AuthoringRendererResult.InvalidSelection, "old scene wrapper still authorized");
        Require(first.Disable() == AuthoringStatus.Complete, "close old host");
        var host = Enable(game, build, load);
        Require(host.Confirm(roots, oldOffer) == AuthoringStatus.Stale &&
                host.Render(roots, AuthoringVisibilityPass.EyeColor, Forbidden) ==
                AuthoringRendererResult.Disabled, "reload requires fresh approval");
        Mark("reload refused");
        ColorCapture(left, "reload_fallback_left");
        Approve(host, roots);
        Require(RenderEyes(host, roots, delegate
        {
            Require(fresh.Body.forceRenderingOff && !fresh.Sibling.forceRenderingOff, "wrong color scope target");
            VerifySlots(fresh);
            Require(host.Render(roots, AuthoringVisibilityPass.Shadow, Forbidden) ==
                    AuthoringRendererResult.Overlap &&
                    host.Render(roots, AuthoringVisibilityPass.Additional, Forbidden) ==
                    AuthoringRendererResult.Overlap, "nested pass admitted");
            Capture(left, "hidden_left", true);
            VerifySlots(fresh);
            Capture(right, "hidden_right", true);
            VerifySlots(fresh);
            Mark("slots hidden pair unchanged");
        }) == AuthoringRendererResult.Rendered, "approved pair refused");
        Mark("pair complete");
        OrdinaryCaptures(host, roots, fresh, "after");
        Mark("slots pair restored");
        ColorCapture(left, "after_left");

        var injected = new ApplicationException("intentional incomplete pair");
        try
        {
            RenderEyes(host, roots, delegate
            {
                Require(fresh.Body.forceRenderingOff && !fresh.Sibling.forceRenderingOff, "wrong fault scope target");
                VerifySlots(fresh);
                Capture(left, "fault_left", true);
                VerifySlots(fresh);
                Mark("slots hidden fault unchanged");
                throw injected;
            });
            throw new InvalidOperationException("fault did not propagate");
        }
        catch (ApplicationException error)
        {
            if (!ReferenceEquals(error, injected)) throw;
        }
        Mark("fault pair discarded");
        OrdinaryCaptures(host, roots, fresh, "fault");
        Mark("slots fault restored");
        ColorCapture(left, "fault_restored_left");

        var revocation = Enable(game, build, load);
        Approve(revocation, roots);
        unsave();
        Require(revocation.Render(roots, AuthoringVisibilityPass.EyeColor, Forbidden) ==
                AuthoringRendererResult.Disabled, "removed rule admitted");
        Mark("unsave refused");
        VerifyOrdinary(fresh);
        ColorCapture(left, "revoked_left");
        Mark("complete");
    }

    static AuthoringProfileVisibility Enable(string game, string build, Func<AuthoringVisibilityRecord> load)
    {
        return new AuthoringProfileVisibility(load(), game, build, load, explicitlyEnabled: true);
    }

    static AuthoringHandle Approve(AuthoringProfileVisibility host, GameObject[] roots)
    {
        AuthoringHandle offered;
        Require(host.Inspect(roots, out offered) == AuthoringStatus.Unique &&
                host.Confirm(roots, offered) == AuthoringStatus.Unique, "exact renderer approval");
        return offered;
    }

    void OrdinaryCaptures(AuthoringProfileVisibility host, GameObject[] roots, Rig rig, string prefix)
    {
        Require(host.Render(roots, AuthoringVisibilityPass.Shadow, Forbidden) == AuthoringRendererResult.Disabled &&
                host.Render(roots, AuthoringVisibilityPass.Additional, Forbidden) == AuthoringRendererResult.Disabled,
                "ordinary passes must remain outside the borrow");
        VerifyOrdinary(rig);
        Capture(shadow, prefix + "_shadow", false);
        ColorCapture(additional, prefix + "_additional");
        VerifyOrdinary(rig);
    }

    void VerifyOrdinary(Rig rig)
    {
        Require(rig.Body.enabled && rig.Sibling.enabled && !rig.Body.forceRenderingOff && !rig.Sibling.forceRenderingOff &&
                rig.Body.shadowCastingMode == ShadowCastingMode.On && rig.Sibling.shadowCastingMode == ShadowCastingMode.On,
                "renderer restoration");
        VerifySlots(rig);
    }

    void VerifySlots(Rig rig)
    {
        var body = rig.Body.sharedMaterials;
        var sibling = rig.Sibling.sharedMaterials;
        Require(body.Length == 2 && sibling.Length == 1 &&
                ReferenceEquals(body[0], sharedMaterial) && ReferenceEquals(body[1], secondSlotMaterial) &&
                ReferenceEquals(sibling[0], sharedMaterial), "body or shared sibling material slot changed");
    }

    Rig CreateRig()
    {
        var root = new GameObject("Rig");
        Require(root.scene.name == "Visibility", "expected disposable Visibility scene");
        var body = Cube("Body/Inner", root, Objects, new Vector3(-1.3f, 1, 0), new Vector3(.5f, .6f, .5f), sharedMaterial);
        var filter = body.GetComponent<MeshFilter>();
        filter.sharedMesh = BodyMesh();
        body.sharedMaterials = new[] { sharedMaterial, secondSlotMaterial };
        return new Rig { Root = root, Body = body,
            Sibling = Cube("Accessory", root, Objects, new Vector3(1.6f, 1, 0), new Vector3(.5f, .6f, .5f), sharedMaterial) };
    }

    static Mesh BodyMesh()
    {
        // Split the outer cube at x=0. Both slots have visible front faces, with no overlapping internal face.
        var vertices = new Vector3[16];
        var mesh = new Mesh { name = "I59 two-slot body" };
        var triangles = new int[2][];
        for (int slot = 0; slot < 2; slot++)
        {
            float x0 = slot == 0 ? -.5f : 0;
            float x1 = slot == 0 ? 0 : .5f;
            var half = new[]
            {
                new Vector3(x0, -.5f, -.5f), new Vector3(x1, -.5f, -.5f),
                new Vector3(x1, .5f, -.5f), new Vector3(x0, .5f, -.5f),
                new Vector3(x0, -.5f, .5f), new Vector3(x1, -.5f, .5f),
                new Vector3(x1, .5f, .5f), new Vector3(x0, .5f, .5f)
            };
            Array.Copy(half, 0, vertices, slot * half.Length, half.Length);
            var sides = new[] { 0,3,2, 0,2,1, 4,5,6, 4,6,7, 3,7,6, 3,6,2, 0,1,5, 0,5,4 };
            var outside = slot == 0 ? new[] { 0,4,7, 0,7,3 } : new[] { 1,2,6, 1,6,5 };
            var indices = new int[sides.Length + outside.Length];
            Array.Copy(sides, indices, sides.Length);
            Array.Copy(outside, 0, indices, sides.Length, outside.Length);
            for (int i = 0; i < indices.Length; i++) indices[i] += slot * half.Length;
            triangles[slot] = indices;
        }
        mesh.vertices = vertices;
        mesh.subMeshCount = 2;
        mesh.SetTriangles(triangles[0], 0);
        mesh.SetTriangles(triangles[1], 1);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static MeshRenderer Cube(string name, GameObject parent, int layer, Vector3 position, Vector3 scale, Material material)
    {
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = name;
        cube.layer = layer;
        if (parent != null) cube.transform.SetParent(parent.transform, false);
        cube.transform.position = position;
        cube.transform.localScale = scale;
        var renderer = cube.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        return renderer;
    }

    static Camera View(string name, Vector3 position, Quaternion orientation, float size, int mask, Color background)
    {
        var view = new GameObject("Visibility " + name).AddComponent<Camera>();
        view.enabled = false;
        view.orthographic = true;
        view.orthographicSize = size;
        view.aspect = (float)Width / Height;
        view.transform.SetPositionAndRotation(position, orientation);
        view.clearFlags = CameraClearFlags.SolidColor;
        view.backgroundColor = background;
        view.cullingMask = mask;
        view.renderingPath = RenderingPath.Forward;
        view.allowHDR = view.allowMSAA = false;
        view.targetTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
        return view;
    }

    AuthoringRendererResult RenderEyes(AuthoringProfileVisibility host, GameObject[] roots, Action draw)
    {
        var result = AuthoringRendererResult.Disabled;
        WithoutShadowLight(() => result = host.Render(roots, AuthoringVisibilityPass.EyeColor, draw));
        return result;
    }

    void ColorCapture(Camera camera, string name)
    {
        WithoutShadowLight(() => Capture(camera, name, true));
    }

    void WithoutShadowLight(Action render)
    {
        Require(shadowLight.isActiveAndEnabled, "fixture shadow light was not restored");
        shadowLight.enabled = false;
        try { render(); }
        finally { shadowLight.enabled = true; }
    }

    void Capture(Camera camera, string name, bool objectIds)
    {
        Require(objectIds != shadowLight.isActiveAndEnabled, "capture has the wrong shadow light state");
        if (objectIds) camera.RenderWithShader(unlit, "");
        else camera.Render();
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = camera.targetTexture;
            pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
            File.WriteAllBytes(Path.Combine(output, name + ".rgb"), pixels.GetRawTextureData());
        }
        finally { RenderTexture.active = previous; }
        Mark("image " + name);
    }

    void Mark(string line) { File.AppendAllText(Path.Combine(output, "markers.txt"), line + "\n"); }
    static void Forbidden() { throw new InvalidOperationException("unexpected draw"); }
    static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
}
