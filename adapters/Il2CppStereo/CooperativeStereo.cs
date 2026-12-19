using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Scripting;

namespace Ugevr
{
    // Unity 2019 AOT binding for the owner's pipeline guard. No viewmodel pass
    // or Mono camera borrowing stack is compiled into this cooperative player.
    internal static class ViewmodelPass
    {
        internal static bool BuiltIn { get { return GraphicsSettings.currentRenderPipeline == null; } }
    }
}

namespace Ugevr.Il2Cpp
{
    internal sealed class CooperativeStereo
    {
        readonly OpenXRBuiltInOwner owner;
        readonly Thread thread = Thread.CurrentThread;
        Camera source;
        Snapshot current;
        int sequence;
        bool stopped, pumping;

        // These exact overloads are bound by name by the shared scheduler.
        // Keep static call sites through engine stripping, without issuing test events.
        [Preserve]
        static void KeepSchedulerBindings(CommandBuffer buffer, IntPtr callback, int ticket, IntPtr data)
        {
            buffer.IssuePluginEventAndData(callback, ticket, data);
            Graphics.ExecuteCommandBuffer(buffer);
        }

        internal CooperativeStereo(string loader)
        {
            // StartupCamera.Read checks its Unity thread before consulting Unity objects.
            if (!StartupCamera.Read(out current) || current.camera == 0 || current.destroyed != 0)
                throw new InvalidOperationException("Cooperative camera unavailable");
            source = Camera.main;
            if (!OwnsSample()) throw new InvalidOperationException("Cooperative camera changed");
            owner = new OpenXRBuiltInOwner(loader, OwnsSample, 1, true);
        }

        void CheckThread()
        {
            if (Thread.CurrentThread != thread)
                throw new InvalidOperationException("Stereo requires the startup camera thread");
        }

        // The production owner calls this again after rendering, before queueing
        // the pair. An eye callback may replace the camera or disable startup.
        bool OwnsSample()
        {
            Snapshot latest;
            if (stopped || !StartupCamera.Read(out latest) || latest.sequence != current.sequence ||
                latest.generation != current.generation || source == null ||
                !ReferenceEquals(Camera.main, source) || !CameraLifetime.DesktopCandidate(source) ||
                source.GetInstanceID() != current.camera || source.gameObject.scene.handle != current.scene)
                return false;
            var p = source.transform.position;
            var q = source.transform.rotation;
            return p.x == current.x && p.y == current.y && p.z == current.z &&
                q.x == current.qx && q.y == current.qy && q.z == current.qz && q.w == current.qw;
        }

        internal OpenXRD3D11Scheduler.Pass Pump(out OpenXRD3D11Handoff.Frame frame)
        {
            CheckThread();
            Snapshot sample;
            if (stopped || pumping || !StartupCamera.Read(out sample) || sample.sequence <= sequence ||
                sample.destroyed != 0 || sample.generation != current.generation ||
                sample.camera != current.camera || sample.scene != current.scene)
                throw new InvalidOperationException("Camera identity or native sample stale");
            current = sample;
            sequence = sample.sequence;
            pumping = true;
            try
            {
                if (!OwnsSample()) throw new InvalidOperationException("Desktop camera changed");
                var result = owner.Pump(source);
                if (!OwnsSample()) throw new InvalidOperationException("Desktop camera changed during rendering");
                frame = owner.LastScheduled;
                return result;
            }
            finally { pumping = false; }
        }

        internal bool Read(out OpenXRD3D11Host.Status status)
        {
            CheckThread();
            return owner.Read(out status);
        }

        internal bool TryDrain()
        {
            CheckThread();
            stopped = true;
            if (pumping || !owner.TryDrain()) return false;
            source = null;
            return true;
        }
    }
}
