using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class QueueProbe : MonoBehaviour
{
    [StructLayout(LayoutKind.Sequential)]
    struct Receipt
    {
        public uint issuer, boot, bind, submit, marker, events, left, right;
        public int first;
        public uint resets;
        public ulong luid, device, queue;
    }

    [DllImport("UgevrV7Queue", CallingConvention = CallingConvention.Cdecl)]
    static extern int V7Next(out IntPtr callback, out int id, out Receipt report);

    float deadline;
    bool halted;

    void Start()
    {
        deadline = Time.realtimeSinceStartup + 20;
        if (Application.unityVersion != "6000.0.64f1" || Application.isEditor ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 ||
            !SystemInfo.graphicsMultiThreaded || IntPtr.Size != 8 || Marshal.SizeOf(typeof(Receipt)) != 64)
        {
            halted = true;
            Debug.LogError("V7_QUEUE incompatible host");
            Application.Quit(1);
        }
    }

    void Update()
    {
        if (halted) return;
        try
        {
            if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException();
            IntPtr callback;
            int id;
            Receipt r;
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
                r.bind != 0 && r.first > 0 && r.events == 3 && r.left == 91 && r.right == 91 &&
                r.luid != 0 && r.device != 0 && r.queue != 0;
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
