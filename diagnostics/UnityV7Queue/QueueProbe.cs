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

    [DllImport("UgevrV7Queue", CallingConvention = CallingConvention.Cdecl)]
    static extern int V7Series(uint frame, IntPtr left, IntPtr right);

    uint frame;
    readonly RenderTexture[] replacement = new RenderTexture[2];
    readonly IntPtr[] pending = new IntPtr[2];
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
            if (frame <= 1)
            {
                eyes[i] = new RenderTexture(13, 7, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                if (!eyes[i].Create()) throw new InvalidOperationException("target allocation");
            }
            if (frame == 3)
            {
                replacement[i] = new RenderTexture(13, 7, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                if (!replacement[i].Create()) throw new InvalidOperationException("replacement");
                pending[i] = replacement[i].GetNativeTexturePtr();
                if (pending[i] == IntPtr.Zero || Array.IndexOf(offered, pending[i]) >= 0 || pending[0] == pending[1])
                    throw new InvalidOperationException("replacement alias");
            }
            uploads[i] = new Texture2D(13, 7, TextureFormat.RGBA32, false, true);
            var pixels = new Color32[91];
            for (int j = 0; j < pixels.Length; ++j)
            {
                int x = j % 13;
                if (frame != 0)
                {
                    byte stripe = (byte)(x == ((int)frame + 5 * i) % 13 ? 255 : 0);
                    pixels[j] = new Color32((byte)(i == 0 ? frame : 0), (byte)(i == 1 ? frame : 0), stripe, 255);
                    continue;
                }
                pixels[j] = i == 0 && x >= 1 && x < 5 ? new Color32(255, 0, 0, 255) :
                    i == 1 && x >= 6 && x < 12 ? new Color32(0, 255, 0, 255) : new Color32(0, 0, 0, 255);
            }
            uploads[i].SetPixels32(pixels);
            uploads[i].Apply(false, true);
            if (uploads[i].graphicsFormat != GraphicsFormat.R8G8B8A8_UNorm)
                throw new InvalidOperationException("upload format");
            Graphics.CopyTexture(uploads[i], eyes[i]);
            IntPtr ptr = eyes[i].GetNativeTexturePtr();
            if (frame > 1 && ptr != (frame == 4 ? pending[i] : offered[i]))
                throw new InvalidOperationException("source changed");
            offered[i] = ptr;
        }
        if (!Owned(0) || !Owned(1) || offered[0] == offered[1]
            || (frame == 0 ? V7Offer(offered[0], offered[1]) : V7Series(frame, offered[0], offered[1])) != 1)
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
    bool halted, nextPair;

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
        string[] args = Environment.GetCommandLineArgs();
        int modes = Array.FindAll(args, a => a == "-v7-targets" || a == "-v7-series").Length;
        if (modes > 1) { Debug.LogError("V7_QUEUE conflicting profiles"); Application.Quit(1); return; }
        targets = modes == 1;
        if (Array.IndexOf(args, "-v7-series") >= 0) frame = 1;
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
            if (frame > 0 && nextPair)
            {
                nextPair = false;
                Offer();
                Debug.Log("V7_OFFER left=" + offered[0].ToString("x16") + " right=" + offered[1].ToString("x16"));
                return;
            }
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
                r.bind != 0 && r.first > 0 && r.events == (targets && frame <= 1 ? 4 : 3) && r.left == 91 && r.right == 91 &&
                r.luid != 0 && r.device != 0 && r.queue != 0;
            if (targets)
            {
                ulong before, value, completed;
                int complete = V7Completion(out before, out value, out completed);
                bool final = frame == 0 || frame == 3 || frame == 6;
                ok = ok && complete == 1 && before < value && value <= completed && completed < ulong.MaxValue;
                if (frame != 0 && !ok) throw new InvalidOperationException("series retirement");
                if (final) ReleaseEyes();
                else foreach (var upload in uploads) Destroy(upload);
                bool released = !eyes[0].IsCreated() && !eyes[1].IsCreated();
                ok = ok && (final ? released : Owned(0) && Owned(1));
                if (frame != 0)
                {
                    if (!ok) throw new InvalidOperationException("series ownership");
                    Debug.Log("V7_SERIES frame=" + frame + " generation=" + (frame <= 3 ? 1 : 2));
                }
                Debug.Log("V7_TARGETS left=" + offered[0].ToString("x16") + " right=" +
                    offered[1].ToString("x16") + " before=" + before + " value=" + value +
                    " completed=" + completed + " released=" + released);
            }
            Debug.Log("V7_QUEUE state=" + state + " issuer=" + r.issuer + " boot=" + r.boot +
                " bind=" + r.bind + " submit=" + r.submit + " marker=" + r.marker +
                " first=" + r.first + " events=" + r.events + " resets=" + r.resets +
                " luid=" + r.luid.ToString("x16") + " device=" + r.device.ToString("x16") +
                " queue=" + r.queue.ToString("x16") + " pixels=" + r.left + "," + r.right);
            if (frame > 0 && frame < 6)
            {
                if (frame == 3) Array.Copy(replacement, eyes, 2);
                ++frame;
                nextPair = true;
                halted = false;
                return;
            }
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
