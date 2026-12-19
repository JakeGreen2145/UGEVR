using System;
using System.Runtime.InteropServices;
#if !V7_HOST_CHECK
using UnityEngine;
using UnityEngine.Experimental.Rendering;
#endif

internal static class QueueHost
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Receipt
    {
        public uint issuer, boot, bind, submit, marker, events, left, right;
        public int first;
        public uint resets;
        public ulong luid, device, queue;
    }

    internal static bool Accept(string version, bool editor, string api, bool threaded,
                                string mode, int pointer, int receipt, out string row)
    {
        bool accepted = version == "6000.0.64f1" && !editor && api == "Direct3D12" &&
            threaded && mode == "MultiThreaded" && pointer == 8 && receipt == 64;
        row = "V7_HOST version=" + version + " editor=" + editor + " api=" + api +
            " graphicsMultiThreaded=" + threaded + " renderingThreadingMode=" + mode +
            " pointerBytes=" + pointer + " receiptBytes=" + receipt + " accepted=" + accepted;
        return accepted;
    }
}

#if !V7_HOST_CHECK
public sealed class QueueProbe : MonoBehaviour
{
    [DllImport("UgevrV7Queue", CallingConvention = CallingConvention.Cdecl)]
    static extern int V7Next(out IntPtr callback, out int id, out QueueHost.Receipt report);

    [DllImport("UgevrV7Queue", CallingConvention = CallingConvention.Cdecl)]
    static extern int V7Offer(IntPtr left, IntPtr right);
    [DllImport("UgevrV7Queue", CallingConvention = CallingConvention.Cdecl)]
    static extern int V7Completion(out ulong before, out ulong value, out ulong completed);

    readonly RenderTexture[] eyes = new RenderTexture[2];
    readonly Texture2D[] uploads = new Texture2D[2];
    readonly IntPtr[] offered = new IntPtr[2];
    bool targets;

    bool Owned(int i)
    {
        RenderTexture t = eyes[i];
        return t && t.IsCreated() && t.width == 13 && t.height == 7 && t.antiAliasing == 1 &&
            t.graphicsFormat == GraphicsFormat.R8G8B8A8_UNorm && !t.sRGB && !t.useMipMap &&
            offered[i] != IntPtr.Zero && t.GetNativeTexturePtr() == offered[i];
    }

    void Offer()
    {
        for (int i = 0; i < 2; ++i)
        {
            eyes[i] = new RenderTexture(13, 7, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            if (!eyes[i].Create()) throw new InvalidOperationException("target allocation");
            uploads[i] = new Texture2D(13, 7, TextureFormat.RGBA32, false, true);
            var pixels = new Color32[91];
            for (int j = 0; j < pixels.Length; ++j)
            {
                int x = j % 13;
                pixels[j] = i == 0 && x >= 1 && x < 5 ? new Color32(255, 0, 0, 255) :
                    i == 1 && x >= 6 && x < 12 ? new Color32(0, 255, 0, 255) : new Color32(0, 0, 0, 255);
            }
            uploads[i].SetPixels32(pixels);
            uploads[i].Apply(false, true);
            if (uploads[i].graphicsFormat != GraphicsFormat.R8G8B8A8_UNorm)
                throw new InvalidOperationException("upload format");
            Graphics.CopyTexture(uploads[i], eyes[i]);
            offered[i] = eyes[i].GetNativeTexturePtr();
        }
        if (!Owned(0) || !Owned(1) || offered[0] == offered[1] || V7Offer(offered[0], offered[1]) != 1)
            throw new InvalidOperationException("target offer");
    }

    void ReleaseEyes()
    {
        for (int i = 0; i < 2; ++i)
        {
            if (eyes[i]) { eyes[i].Release(); Destroy(eyes[i]); }
            if (uploads[i]) Destroy(uploads[i]);
        }
    }

    float deadline;
    bool halted;

    void Start()
    {
        halted = true;
        deadline = Time.realtimeSinceStartup + 20;
        string row;
        bool accepted = QueueHost.Accept(Application.unityVersion, Application.isEditor,
            SystemInfo.graphicsDeviceType.ToString(), SystemInfo.graphicsMultiThreaded,
            SystemInfo.renderingThreadingMode.ToString(), IntPtr.Size,
            Marshal.SizeOf(typeof(QueueHost.Receipt)), out row);
        if (!accepted)
        {
            Debug.LogError(row);
            Application.Quit(1);
            return;
        }
        Debug.Log(row);
        targets = Array.IndexOf(Environment.GetCommandLineArgs(), "-v7-targets") >= 0;
        if (targets)
        {
            try { Offer(); }
            catch (Exception e)
            {
                ReleaseEyes();
                Debug.LogError("V7_QUEUE offer refused " + e);
                Application.Quit(1);
                return;
            }
            Debug.Log("V7_OFFER left=" + offered[0].ToString("x16") + " right=" + offered[1].ToString("x16"));
        }
        halted = false;
    }

    void Update()
    {
        if (halted) return;
        try
        {
            if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException();
            IntPtr callback;
            int id;
            QueueHost.Receipt r;
            if (targets && (!Owned(0) || !Owned(1)))
                throw new InvalidOperationException("target identity lost");
            int state = V7Next(out callback, out id, out r);
            if (state == 0) return;
            if (state == 1 && callback != IntPtr.Zero)
            {
                GL.IssuePluginEvent(callback, id);
                return;
            }
            if (state != -1 && state != 2) throw new InvalidOperationException("unresolved callback");
            halted = true;
            bool ok = state == 2 && r.resets == 0 && r.issuer != 0 && r.issuer != r.boot &&
                r.issuer != r.submit && r.boot == r.marker && r.marker != 0 && r.bind == r.submit &&
                r.bind != 0 && r.first > 0 && r.events == (targets ? 4 : 3) && r.left == 91 && r.right == 91 &&
                r.luid != 0 && r.device != 0 && r.queue != 0;
            if (targets)
            {
                ulong before, value, completed;
                int complete = V7Completion(out before, out value, out completed);
                ReleaseEyes();
                bool released = !eyes[0].IsCreated() && !eyes[1].IsCreated();
                ok = ok && released && complete == 1 && before < value &&
                    value <= completed && completed < ulong.MaxValue;
                Debug.Log("V7_TARGETS left=" + offered[0].ToString("x16") + " right=" +
                    offered[1].ToString("x16") + " before=" + before + " value=" + value +
                    " completed=" + completed + " released=" + released);
            }
            Debug.Log("V7_QUEUE state=" + state + " issuer=" + r.issuer + " boot=" + r.boot +
                " bind=" + r.bind + " submit=" + r.submit + " marker=" + r.marker +
                " first=" + r.first + " events=" + r.events + " resets=" + r.resets +
                " luid=" + r.luid.ToString("x16") + " device=" + r.device.ToString("x16") +
                " queue=" + r.queue.ToString("x16") + " pixels=" + r.left + "," + r.right);
            Application.Quit(ok ? 0 : 1);
        }
        catch (Exception e)
        {
            halted = true;
            // Do not turn a lost callback or ambiguous GPU completion into
            // an ordinary player exit. Retain custody for the validator.
            Debug.LogError("V7_QUEUE unresolved " + e);
        }
    }
}
#endif
