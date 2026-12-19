using System;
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
        int sequence;
        bool stopped;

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
            Snapshot sample;
            if (!StartupCamera.Read(out sample) || sample.camera == 0)
                throw new InvalidOperationException("Cooperative camera unavailable");
            owner = new OpenXRBuiltInOwner(loader, () => !stopped, 1, true);
        }

        static bool Matches(Camera camera, Snapshot sample)
        {
            return camera && Camera.main == camera && CameraLifetime.DesktopCandidate(camera) &&
                camera.GetInstanceID() == sample.camera && camera.gameObject.scene.handle == sample.scene &&
                camera.transform.position.Equals(new Vector3(sample.x, sample.y, sample.z)) &&
                camera.transform.rotation.Equals(new Quaternion(sample.qx, sample.qy, sample.qz, sample.qw));
        }

        internal OpenXRD3D11Scheduler.Pass Pump(out OpenXRD3D11Handoff.Frame frame)
        {
            Snapshot sample;
            var source = Camera.main;
            if (stopped || !StartupCamera.Read(out sample) || sample.sequence <= sequence ||
                sample.destroyed != 0 || !Matches(source, sample))
                throw new InvalidOperationException("Camera identity or native sample stale");
            sequence = sample.sequence;
            var result = owner.Pump(source);
            if (!Matches(source, sample)) throw new InvalidOperationException("Desktop camera changed");
            frame = owner.LastScheduled;
            return result;
        }

        internal bool Read(out OpenXRD3D11Host.Status status) { return owner.Read(out status); }
        internal bool TryDrain()
        {
            stopped = true;
            return owner.TryDrain();
        }
    }
}
