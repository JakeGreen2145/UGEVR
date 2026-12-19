using System;
using System.IO;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    OpenXRBuiltInOwner openXR;
    bool openXRRequested, pumpingXR, stopXR, drainingXR;
    static OpenXRBuiltInOwner retainedXR;

    bool TryOpenXR()
    {
        openXRRequested = true;
        try
        {
            string loader = OpenXRStartup.Loader(Environment.GetCommandLineArgs());
            if (loader == null)
            {
                openXRRequested = false;
                return false;
            }
            if (retainedXR != null) throw new InvalidOperationException("Previous OpenXR drain incomplete.");
            if (IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer ||
                Type.GetType("Mono.Runtime") == null || Application.isEditor ||
                !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")))
                throw new NotSupportedException("OpenXR requires a standalone Windows x64 Mono player without an OpenVR controller session.");
            if (!File.Exists(loader) || !File.Exists(Path.Combine(Path.GetDirectoryName(Application.dataPath), "UGEVR.OpenXR.dll")))
                throw new FileNotFoundException("Missing explicit OpenXR loader or packaged D3D11 host.");
            ExistingXr.RequireInactive();
            openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true);
            Logger.LogInfo("OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.");
        }
        catch (Exception error)
        {
            Logger.LogError("OpenXR startup refused. " + error);
            StopOpenXR();
        }
        return true;
    }

    bool OwnsOpenXR()
    {
        return openXRRequested && !stopXR && isActiveAndEnabled && system == null && !runtimeReady;
    }

    void PumpOpenXR()
    {
        if (stopXR || openXR == null || pumpingXR) return;
        pumpingXR = true;
        try
        {
            ExistingXr.RequireInactive();
            openXR.Pump(SelectCamera());
        }
        catch (Exception error)
        {
            stopXR = true;
            Logger.LogError("OpenXR stopped. " + error);
        }
        finally
        {
            pumpingXR = false;
            if (stopXR) StopOpenXR();
        }
    }

    void StopOpenXR()
    {
        stopXR = true;
        if (openXR == null || pumpingXR || drainingXR || openXR.Drained) return;
        drainingXR = true;
        // Disable/destroy may be the last callback. Keep the lease rooted if
        // the render thread cannot acknowledge shutdown before the player exits.
        retainedXR = openXR;
        try
        {
            if (!openXR.TryDrain())
            {
                FlushOpenXR();
                if (!openXR.TryDrain()) throw new InvalidOperationException("Render drain not acknowledged.");
            }
            retainedXR = null;
            OpenXRD3D11Host.Status status;
            if (!openXR.Read(out status)) throw new InvalidOperationException("Missing final host status.");
            Logger.LogInfo("OpenXR cleanup " + status + " color=" + status.DestroyColor +
                " space=" + status.DestroySpace + " session=" + status.DestroySession + " instance=" + status.DestroyInstance);
        }
        catch (Exception error) { Logger.LogError("OpenXR cleanup failed. " + error); }
        finally { drainingXR = false; }
    }

    // A synchronous one-pixel readback orders the stop event before retirement.
    // Never spin on a render callback that Unity may still be buffering.
    static void FlushOpenXR()
    {
        var previous = RenderTexture.active;
        var target = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32);
        Texture2D pixel = null;
        try
        {
            RenderTexture.active = target;
            pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
        }
        finally
        {
            RenderTexture.active = previous;
            if (pixel) Destroy(pixel);
            RenderTexture.ReleaseTemporary(target);
        }
    }
}
