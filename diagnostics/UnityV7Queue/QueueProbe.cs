using System;
using System.Runtime.InteropServices;
#if !V7_HOST_CHECK
using UnityEngine;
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
#endif
