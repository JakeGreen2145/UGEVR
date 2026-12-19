using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

public sealed class V5PlayerProbe : MonoBehaviour
{
    const string Dll = "UgevrV5Player";
    [StructLayout(LayoutKind.Sequential)]
    struct Ticket { public IntPtr Callback; public int Event; public IntPtr Token; }

    [DllImport(Dll)] static extern IntPtr ProbeBootstrap();
    [DllImport(Dll)] static extern int ProbeInitialized();
    [DllImport(Dll)] static extern int ProbeStage(IntPtr left, IntPtr right, out Ticket ticket);
    [DllImport(Dll)] static extern int ProbePoll();
    [DllImport(Dll)] static extern IntPtr ProbeSeal();
    [DllImport(Dll)] static extern int ProbeFinished();
    [DllImport(Dll)] static extern IntPtr ProbeReport();

    enum Phase { Boot, Copy, Marker, Done }
    Phase phase;
    RenderTexture left, right;
    float deadline;
    int frames;
    int markerFrames;
    string refusal;
    bool loaded;

    static RenderTexture Eye()
    {
        var eye = new RenderTexture(13, 7, 0, GraphicsFormat.R8G8B8A8_UNorm);
        eye.useMipMap = false;
        eye.antiAliasing = 1;
        if (!eye.Create() || eye.graphicsFormat != GraphicsFormat.R8G8B8A8_UNorm)
            throw new InvalidOperationException("RGBA8 unavailable");
        return eye;
    }

    void Start()
    {
        try
        {
            if (Application.isEditor || Application.platform != RuntimePlatform.WindowsPlayer ||
                IntPtr.Size != 8 || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 ||
                Application.unityVersion != "2019.4.31f1" || GraphicsSettings.renderPipelineAsset != null)
                throw new InvalidOperationException("Wrong player");
            Application.runInBackground = true;
            var callback = ProbeBootstrap();
            loaded = true;
            if (callback == IntPtr.Zero) throw new InvalidOperationException("Missing registry");
            deadline = Time.realtimeSinceStartup + 5;
            GL.IssuePluginEvent(callback, 0);
        }
        catch (Exception error) { End(error.Message); }
    }

    void Schedule()
    {
        left = Eye();
        right = Eye();
        Ticket ticket;
        if (ProbeStage(left.GetNativeTexturePtr(), right.GetNativeTexturePtr(), out ticket) != 1)
            throw new InvalidOperationException("Stage refused");
        using (var commands = new CommandBuffer())
        {
            commands.SetRenderTarget(left);
            commands.ClearRenderTarget(false, true, Color.red);
            commands.SetRenderTarget(right);
            commands.ClearRenderTarget(false, true, Color.green);
            commands.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            commands.IssuePluginEventAndData(ticket.Callback, ticket.Event, ticket.Token);
            Graphics.ExecuteCommandBuffer(commands);
        }
        phase = Phase.Copy;
    }

    void Seal()
    {
        phase = Phase.Marker;
        var callback = ProbeSeal();
        if (callback == IntPtr.Zero) { End("Seal refused"); return; }
        deadline = Time.realtimeSinceStartup + 2;
        GL.IssuePluginEvent(callback, 0);
    }

    void Update()
    {
        if (phase == Phase.Done) return;
        try
        {
            if (phase == Phase.Marker)
            {
                if (++markerFrames > 30 || Time.realtimeSinceStartup >= deadline)
                    End("Marker timeout");
                else
                {
                    int status = ProbeFinished();
                    if (status != 0) End(status == 1 ? null : "Marker refused");
                }
                return;
            }
            if (++frames > 120 || Time.realtimeSinceStartup >= deadline)
            {
                refusal = phase + " timeout";
                Seal();
                return;
            }
            if (phase == Phase.Boot)
            {
                int init = ProbeInitialized();
                if (init < 0) throw new InvalidOperationException("No v5 generation");
                if (init == 1) Schedule();
            }
            else if (phase == Phase.Copy)
            {
                int status = ProbePoll();
                if (status < 0) refusal = "Copy refused " + status;
                if (status != 0) Seal();
            }
        }
        catch (Exception error)
        {
            if (refusal == null) refusal = phase + " " + error.Message;
            if (phase == Phase.Marker) End(refusal);
            else Seal();
        }
    }

    void End(string error)
    {
        if (phase == Phase.Done) return;
        phase = Phase.Done;
        string reason = refusal ?? error;
        string report = loaded ? Marshal.PtrToStringAnsi(ProbeReport()) : "unloaded";
        if (reason == null)
        {
            left.Release();
            right.Release();
            Debug.Log("UGEVR_V5 pass frames=" + frames + " cleanup=" + markerFrames + " " + report);
        }
        else Debug.LogError("UGEVR_V5 refused=" + reason + " " + report);
        Application.Quit(reason == null ? 0 : 1);
    }
}
