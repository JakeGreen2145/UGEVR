using System;
using Ugevr;

static class DepthShutdownChecks
{
    // Both paths refuse shutdown. Only the matching diagnostics can prove idle.
    sealed class PendingQueue : IOpenXrDepthMotionAbiTransport, IDisposable
    {
        internal bool Session;
        internal int Calls, Releases;
        internal uint Unproven = 1;
        internal ulong Copies;
        internal OpenXrDepthMotionRuntimeHost Host;
        internal readonly IntPtr Queue = new IntPtr(42);

        public void Dispose()
        {
            ++Releases;
            if (Host.TryShutdown(0, "nested")) throw new Exception("Recursive shutdown accepted");
        }

        int Stop(bool session, IntPtr queue)
        {
            if (Session != session || queue != Queue) throw new Exception("Wrong depth owner");
            ++Calls;
            return OpenXrDepthMotionBridge.StatusInternalError;
        }

        public int Shutdown(IntPtr queue, uint timeout) => Stop(false, queue);
        public int SessionShutdown(IntPtr queue, uint timeout) => Stop(true, queue);
        int Read(bool session, ref OpenXrDepthSubmitDiagnostics d)
        {
            if (Session != session) throw new Exception("Wrong diagnostics");
            d.HasUnprovenGpuWork = Unproven;
            d.InFlightCopyResources = Copies;
            return 0;
        }
        public int ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics d) => Read(false, ref d);
        public int SessionReadDiagnostics(ref OpenXrDepthSubmitDiagnostics d) => Read(true, ref d);
        public int InitializeD3D12(IntPtr device, ref OpenXrDepthSubmitConfig c) => 0;
        public int SessionBindD3D12(IntPtr device, IntPtr queue, ref OpenXrDepthSessionBinding b) => 0;
        public int IsEnvEnabled() => 1;
        public int InitializeD3D11(IntPtr device, ref OpenXrDepthSubmitConfig c) => throw new NotSupportedException();
        public int SessionBindD3D11(IntPtr device, ref OpenXrDepthSessionBinding b) => throw new NotSupportedException();
        public int DiscoverExtensions(IntPtr p, uint count, ref OpenXrDepthExtensionSupport s) => throw new NotSupportedException();
        public int SessionAssembleD3D11Layers(ref OpenXrDepthD3D11AssembleInput i, IntPtr views,
            ref OpenXrDepthAttachResult r) => throw new NotSupportedException();
        public int SessionAssembleD3D12Layers(ulong s, ulong generation, ulong number, long time, IntPtr views,
            ref OpenXrDepthAttachResult r) => throw new NotSupportedException();
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (bool session in new[] { false, true })
        {
            var queue = new PendingQueue { Session = session };
            var options = new OpenXrDepthMotionPrerequisites {
                BackendApi = OpenXrDepthBackendApi.D3D12, NativeDevice = new IntPtr(1),
                DepthExtensionEnabled = true, XrSession = 2, DepthSwapchain = 3,
                D3D12SubmitQueue = queue.Queue, D3D12SubmitQueueLease = queue
            };
            Action<string> throwingLog = _ => throw new InvalidOperationException("logger offline");
            var host = queue.Host = session
                ? OpenXrDepthMotionRuntimeHost.TryStartSession(true, options, queue, throwingLog, throwingLog)
                : OpenXrDepthMotionRuntimeHost.TryStart(true, options, queue, throwingLog, throwingLog);
            check(!host.TryShutdown(0, "unproven") && host.Draining && host.HasRetainedD3D12QueueLease &&
                host.LastStatus == OpenXrDepthMotionBridge.StatusInternalError, "Unproven work retains the queue and failure status");
            queue.Unproven = 0;
            queue.Copies = 1;
            check(!host.TryShutdown(0, "pending") && queue.Releases == 0, "Outstanding copies retain the queue");
            queue.Copies = 0;
            check(host.TryShutdown(0, "idle") && host.Stopped && !host.HasRetainedD3D12QueueLease &&
                host.TryShutdown(0, "again") && queue.Releases == 1 && queue.Calls == 3,
                "An idle backend releases the queue once across nested and repeated shutdown");
        }
    }
}
