using System;
using UnityEngine;
using Ugevr;
using S = Ugevr.UnityD3D12Scheduler;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace AOT
{
    public sealed class MonoPInvokeCallbackAttribute : Attribute
    {
        public MonoPInvokeCallbackAttribute(Type type) {}
    }
}
namespace Valve.VR { public struct HmdMatrix34_t {} }
namespace Ugevr
{
    struct StereoOptics
    {
        internal struct Eye
        {
            internal RigidPose EyeToHead;
            internal EyeFrustum Frustum(double near, double far) { return new EyeFrustum(-1, 1, -.8, .9, near, far); }
        }
    }
}

static partial class Contract
{
    static void MonoEyes(Camera source, Xr.Prediction p)
    {
        var head = new RigidPose(new Position(0, 1, 2), Orientation.Identity);
        var optics = new StereoOptics.Eye { EyeToHead = new RigidPose(new Position(-.032, 0, 0), Orientation.Identity) };
        p.Left = UnityD3D12Eyes.View(head, optics);
        p.Right = UnityD3D12Eyes.View(new S.XRView { X = .032f, Y = 1, Z = -2, Qw = 1,
            Left = -.7f, Right = .8f, Down = -.6f, Up = .7f });
        Near(p.Left.X, -.032);
        Near(p.Left.Z, -2);
        Near(p.Left.AngleDown, Math.Atan(-.8));
        Camera.during = delegate {};
        Camera.CameraCallback listener = delegate {};
        Camera.onPreRender += listener;
        foreach (var kind in new[] { RenderPipelineKind.BuiltIn, RenderPipelineKind.Universal, RenderPipelineKind.HighDefinition })
        {
            int start = RenderTexture.allocated.Count;
            var pipeline = kind == RenderPipelineKind.BuiltIn ? null : new SrpEyes { Current = true, Kind = kind };
            using (var producer = new UnityD3D12Eyes(new CameraLifetime(new RenderActivity()), new TrackingOrigin(), () => true))
            {
                producer.Pipeline = pipeline;
                for (int i = 0; i < 20; ++i)
                {
                    ++Time.frameCount;
                    Check(producer.Draw(source, p, 1, true, true), "D3D12 warmup");
                    Check(producer.Input.History == (i == 0 ? 0u : 1u), "D3D12 history");
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i)
                {
                    ++Time.frameCount;
                    Check(producer.Draw(source, p, 1, true, true), "D3D12 draw");
                    var snapshot = producer.Snapshot(new S.XRFrame { Number = (ulong)i + 1 },
                        new S.MonoOutput { DepthLeft = new IntPtr(1), DepthRight = new IntPtr(2),
                            MotionLeft = new IntPtr(3), MotionRight = new IntPtr(4) });
                    Check(snapshot.HasValue && snapshot.Value.Encoding == 4 && snapshot.Value.Frame.Number == (ulong)i + 1,
                        "D3D12 snapshot");
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(bytes == 0, "D3D12 allocation " + bytes);
                Console.WriteLine(kind + " D3D12 1000 eye pairs allocated " + bytes + " B");
                if (pipeline != null)
                {
                    pipeline.missing = true;
                    ++Time.frameCount;
                    Check(producer.Draw(source, p, 1, true, true) && producer.Input.DepthLeft == IntPtr.Zero,
                        "missing motion must preserve color only");
                }
                var first = producer.Input.Left;
                ++p.Width;
                Check(producer.Draw(source, p, 1, true, false) && producer.Input.Left != first &&
                    !RenderTexture.allocated[start].created, "D3D12 resize");
                --p.Width;
                Check(source.enabled && !source.targetTexture && source.transform.position.x == 10, "desktop state");
            }
            Check(Camera.onPreRender == listener, "D3D12 callback leak");
            for (int i = start; i < RenderTexture.allocated.Count; ++i)
                Check(!RenderTexture.allocated[i].created, "D3D12 target leak");
        }
        Camera.onPreRender -= listener;
    }
}
