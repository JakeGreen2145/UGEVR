using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using Valve.VR;
using Ugevr;

public sealed class AlternatingEyesProbe : MonoBehaviour
{
    Camera desktop;
    [SerializeField] GameObject marker = null;
    Texture2D readback;
    AlternatingEyeSpectator owner;
    int updates, fixedUpdates, samples;
    readonly List<Observation> draws = new List<Observation>();
    bool perturbRender;
    byte[] lastMirror;
    StereoMirrorFrame? previous;

    struct Observation
    {
        internal int Eye, Frame, Updates, FixedUpdates;
        internal float MarkerX, CameraX;
    }

    void Update()
    {
        updates++;
        if (marker) marker.transform.position = new Vector3(-0.65f + (updates % 11) * 0.13f, 0.45f, 3);
    }

    void FixedUpdate() { fixedUpdates++; }

    void Observe(Camera camera)
    {
        if (camera == desktop || !camera.targetTexture) return;
        int eye = camera.name == "UGEVR spectator eye 0" ? 0 :
                  camera.name == "UGEVR spectator eye 1" ? 1 : -1;
        if (eye == -1) return;
        draws.Add(new Observation { Eye = eye, Frame = Time.frameCount, Updates = updates,
            FixedUpdates = fixedUpdates, MarkerX = marker.transform.position.x,
            CameraX = camera.transform.position.x });
        if (perturbRender) camera.ResetProjectionMatrix();
    }

    Camera CreateDesktop()
    {
        var stage = new GameObject("Controlled desktop");
        stage.transform.SetParent(transform, false);
        stage.tag = "MainCamera";
        var camera = stage.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color32(18, 24, 40, 255);
        camera.allowHDR = false;
        camera.allowMSAA = false;
        return camera;
    }

    RigidPose Head()
    {
        samples++;
        return new RigidPose(new Position((updates % 7) * 0.027, 0, 0), Orientation.Identity);
    }

    static StereoOptics.Eye Optics(int side)
    {
        return new StereoOptics.Eye(-0.8f, 0.8f, -0.6f, 0.6f, new HmdMatrix34_t {
            m0 = 1, m5 = 1, m10 = 1, m3 = side == 0 ? -0.12f : 0.12f
        });
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    byte[] ScreenPixels()
    {
        RenderTexture.active = null;
        readback.ReadPixels(new Rect(0, 0, 640, 480), 0, 0, false);
        return readback.GetRawTextureData();
    }

    static bool Same(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // Independent pinhole oracle for the front face of a red moving cube.
    static void CheckMarker(byte[] pixels, Observation draw)
    {
        long sumX = 0, sumY = 0;
        int count = 0;
        for (int y = 0; y < 480; y++)
            for (int x = 0; x < 640; x++)
            {
                int start = (y * 640 + x) * 3;
                if (pixels[start] < 180 || pixels[start + 1] > 60 || pixels[start + 2] > 60) continue;
                sumX += x;
                sumY += y;
                count++;
            }
        float cameraX = (draw.Updates % 7) * 0.027f + (draw.Eye == 0 ? -0.12f : 0.12f);
        double expectedX = 320 * (1 + (draw.MarkerX - cameraX) / (0.8 * 2.9));
        double expectedY = 240 * (1 + 0.45 / (0.6 * 2.9));
        Require(Math.Abs(draw.CameraX - cameraX) < 0.0001 && count > 100 &&
            Math.Abs((double)sumX / count - expectedX) < 4 && Math.Abs((double)sumY / count - expectedY) < 4,
            "Moved geometry or eye projection differs from oracle");
    }

    void CheckStep(int step, StereoCadence cadence, int eye, bool warmup, bool fault, int w)
    {
        var before = ScreenPixels();
        bool color = GL.sRGBWrite;
        int sampleStart = samples;
        draws.Clear();
        StereoMirrorFrame? result = null;
        bool refused = false;
        perturbRender = fault;
        try
        {
            result = owner.Tick(desktop, cadence, eye, w, w * 3 / 4, Head, Optics);
        }
        catch (InvalidOperationException error)
        {
            if (!fault || error.Message != "Eye render or camera state changed") throw;
            refused = true;
        }
        finally { perturbRender = false; }
        Require(refused == fault && RenderTexture.active == null && GL.sRGBWrite == color, "Refusal or restoration");
        int expectedDraws = eye == -1 ? 0 : cadence == StereoCadence.Sequential ? 2 : 1;
        Require(draws.Count == expectedDraws && samples - sampleStart == (expectedDraws == 0 ? 0 : 1),
            "Unexpected camera render or pose sample count");
        foreach (var draw in draws)
            Require(draw.Frame == Time.frameCount && draw.Updates == updates && draw.FixedUpdates == fixedUpdates,
                "Render occurred outside the gameplay state");
        var after = ScreenPixels();
        Require(result.HasValue == (!fault && eye != -1 && !warmup), "Invalid mirror admission");
        var path = Path.GetDirectoryName(Application.consoleLogPath);
        File.WriteAllBytes(Path.Combine(path, step + "-desktop.rgb"), before);
        File.WriteAllBytes(Path.Combine(path, step + "-mirror.rgb"), after);
        foreach (var draw in draws)
            Debug.Log("ALT_DRAW " + step + " " + draw.Eye + " " + draw.Frame + " " +
                draw.Updates + " " + draw.FixedUpdates);
        if (!result.HasValue)
        {
            Require(Same(before, after), "Incomplete or disabled stereo modified the desktop");
            previous = null;
            lastMirror = null;
            return;
        }

        var shown = result.Value;
        var selected = eye == 0 ? shown.Left : shown.Right;
        Require(shown.Cadence == cadence && shown.SelectedEye == eye && shown.DisplayFrame == Time.frameCount &&
            shown.Left.Generation == shown.Right.Generation &&
            shown.Left.ImageTicks > shown.Left.PoseTicks && shown.Right.ImageTicks > shown.Right.PoseTicks,
            "Incorrect mirror provenance");
        if (cadence == StereoCadence.Sequential)
            Require(draws[0].Eye == 0 && draws[1].Eye == 1 &&
                shown.Left.Frame == Time.frameCount && shown.Right.Frame == Time.frameCount &&
                shown.Left.PoseTicks == shown.Right.PoseTicks && shown.Left.ImageTicks < shown.Right.ImageTicks,
                "Sequential capture differs from baseline");
        else
            Require(Math.Abs(shown.Left.Frame - shown.Right.Frame) == 1 &&
                shown.Left.PoseTicks != shown.Right.PoseTicks &&
                (draws[0].Eye == 0 ? shown.Left.Frame : shown.Right.Frame) == Time.frameCount,
                "Alternating capture was reported as synchronized");

        if (selected.Frame == Time.frameCount)
        {
            CheckMarker(after, draws.Find(draw => draw.Eye == eye));
            if (previous.HasValue && cadence == StereoCadence.Alternating)
                Require(!Same(lastMirror, after), "Updated eye did not move");
        }
        else if (previous.HasValue)
            Require(Same(lastMirror, after), "Retained mirror eye flickered");
        lastMirror = after;
        previous = shown;
        Debug.Log("ALT_MIRROR " + step + " " + shown.Cadence + " " + eye + " " + shown.DisplayFrame + " " +
            shown.Left.Generation + " " + shown.Left.Frame + " " + shown.Left.PoseTicks + " " +
            shown.Left.ImageTicks + " " + shown.Right.Frame + " " + shown.Right.PoseTicks + " " + shown.Right.ImageTicks);
    }

    IEnumerator Start()
    {
        Application.runInBackground = true;
        var renderer = marker ? marker.GetComponent<Renderer>() : null;
        var material = renderer ? renderer.sharedMaterial : null;
        var shader = material ? material.shader : null;
        bool shaderSupported = shader && shader.name == "Unlit/Color" && shader.isSupported && material.passCount > 0;
        Debug.Log("ALT_PLAYER_SHADER " + SystemInfo.graphicsDeviceType + " " +
            (shader ? shader.name : "missing") + " " + shaderSupported + " " + (material ? material.passCount : 0));
        if (!shaderSupported || SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
        {
            Debug.LogError("ALT_REFUSED marker shader or graphics qualification");
            Debug.Log("ALT_END 1");
            Application.Quit(1);
            yield break;
        }
        desktop = CreateDesktop();
        owner = new AlternatingEyeSpectator();
        readback = new Texture2D(640, 480, TextureFormat.RGB24, false);
        Camera.onPostRender += Observe;
        bool alternating = Array.IndexOf(Environment.GetCommandLineArgs(), "-ugevr-alternating-eyes") >= 0;
        Debug.Log("ALT_BEGIN " + Application.unityVersion + " " + SystemInfo.graphicsDeviceType + " " +
            alternating + " " + System.Diagnostics.Stopwatch.Frequency);
        yield return null;
        int exit = 0;
        for (int step = 0; step < (alternating ? 23 : 2); step++)
        {
            if (step == 14)
            {
                desktop.enabled = false;
                desktop = CreateDesktop();
            }
            if (step == 16) SceneManager.SetActiveScene(SceneManager.CreateScene("Replacement scene"));
            if (step == 18) yield return null;
            yield return new WaitForEndOfFrame();
            try
            {
                Require(Screen.width == 640 && Screen.height == 480 &&
                    QualitySettings.activeColorSpace == ColorSpace.Gamma, "Unexpected desktop format");
                var cadence = step < 2 ? StereoCadence.Sequential : StereoCadence.Alternating;
                int eye = step == 20 ? -1 : step >= 7 ? 1 : 0;
                bool warmup = step == 2 || step == 7 || step == 9 || step == 12 ||
                    step == 14 || step == 16 || step == 18 || step == 21;
                CheckStep(step, cadence, eye, warmup, step == 11, step >= 9 ? 160 : 320);
            }
            catch (Exception error) { Debug.LogException(error); exit = 1; break; }
            yield return null;
        }
        Stop();
        Debug.Log("ALT_END " + exit);
        Application.Quit(exit);
    }

    void Stop()
    {
        Camera.onPostRender -= Observe;
        if (owner != null) { owner.Dispose(); owner = null; }
        Destroy(marker);

        Destroy(readback);
    }

    void OnDisable() { Stop(); }
}
