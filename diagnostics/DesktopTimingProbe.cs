using System.IO;
using BepInEx;
using UnityEngine;

// Compiled only into the staged simulator copy. Never part of the injector payload.
[BepInPlugin("ugevr.diagnostics.desktop", "Desktop timing probe", "1.0.0")]
[BepInProcess("Firewatch.exe")]
public sealed class DesktopTimingProbe : BaseUnityPlugin
{
    int width, height;
    bool fullscreen, restoring;
    float next, deadline;
    string path;

    void Awake()
    {
        path = Path.Combine(Paths.GameRootPath, "desktop-probe");
        enabled = Directory.Exists(path);
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < next) return;
        next = now + 0.2f;
        if (width == 0)
        {
            if (!File.Exists(Path.Combine(path, "resize"))) return;
            width = Screen.width;
            height = Screen.height;
            fullscreen = Screen.fullScreen;
            File.WriteAllText(Path.Combine(path, "original"), Mode());
            deadline = now + 90;
            Screen.SetResolution(1280, 720, false);
        }
        else if (!restoring)
        {
            if (now >= deadline || File.Exists(Path.Combine(path, "restore")))
            {
                restoring = true;
                Screen.SetResolution(width, height, fullscreen);
            }
            else if (Screen.width == 1280 && Screen.height == 720 && !Screen.fullScreen &&
                     !File.Exists(Path.Combine(path, "ready")))
                File.WriteAllText(Path.Combine(path, "ready"), Mode());
        }
        else if (Screen.width == width && Screen.height == height && Screen.fullScreen == fullscreen)
        {
            File.WriteAllText(Path.Combine(path, "restored"), Mode());
            enabled = false;
        }
    }

    static string Mode()
    {
        return Screen.width + "x" + Screen.height + " fullscreen=" + Screen.fullScreen;
    }
}
