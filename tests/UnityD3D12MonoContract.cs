using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using S = Ugevr.UnityD3D12Scheduler;

namespace UnityEngine { public static class GL { public static void Flush() {} } }
namespace Valve.VR
{
    [StructLayout(LayoutKind.Sequential, Size = 48)]
    public struct HmdMatrix34_t { public float m0, m1, m2, m3; }
}
namespace Ugevr
{
    static class OpenXRStartup { internal static bool ValidPath(string path) { throw new Exception(); } }
}

static partial class Contract
{
    [DllImport(Fixture)] static extern IntPtr LiveSetup([Out] IntPtr[] resources, int interfaceVersion);
    [DllImport(Fixture)] static extern void LiveTransition(int restore);
    [DllImport("UgevrUnityD3D12.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrD3D12VrsAvailable();

    static void LiveMono(string mode)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D12;
        var resources = new IntPtr[5];
        var aux = new IntPtr[6];
        var registry = Setup(resources);
        var vr = LiveSetup(aux, mode == "V5" ? 5 : mode == "V6" ? 6 : 7);
        UnityPluginLoad(registry);
        // Hardware probe fails closed cleanly on WARP (no Tier-2 VRS) without crashing or poisoning the adapter.
        Check(!UgevrD3D12VrsAvailable());
        var gen = S.Read().Generation;
        var live = new S.Live();
        var input = new S.MonoInput { Left = resources[0], Right = resources[1], Width = 13, Height = 7 };
        Check(Marshal.SizeOf(typeof(S.MonoInput)) == 64 && Marshal.SizeOf(typeof(S.MonoOutput)) == 152);
        if (mode == "XR")
        {
            var host = PrepareXR();
            WarpXR(new IntPtr[4]);
            var binding = Ugevr.UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(gen);
            live.Attach(gen, binding.Queue, IntPtr.Zero, Marshal.ReadIntPtr(host), Marshal.ReadIntPtr(host, 8), false, true);
            Deliver();
            TraceXR("QSHKVGCI", IntPtr.Zero);
            Check(live.Ready() && live.Warp);
            input.DepthLeft = aux[0]; input.DepthRight = aux[1]; input.MotionLeft = aux[2]; input.MotionRight = aux[3];
            // Exercise adaptive SpaceWarp on a warp-capable XR session:
            // frame 1 = Dormant (color-only, zero depth/motion staged),
            // frame 2 = Active seed (History=0, color-only submission),
            // frames 3-4 = Active continuous SpaceWarp submissions.
            for (ulong number = 1; number <= 4; ++number)
            {
                var frame = XR(S.XRPhase.Ready).Frame;
                frame.Number = number;
                live.XR(S.XRStep.Predict, frame);
                Deliver();
                frame = XR(S.XRPhase.Predicted).Frame;
                DrawXR(0);
                LiveTransition(0);
                var frameInput = input;
                if (number == 1)
                {
                    frameInput.DepthLeft = frameInput.DepthRight = IntPtr.Zero;
                    frameInput.MotionLeft = frameInput.MotionRight = IntPtr.Zero;
                    frameInput.History = 0;
                }
                else
                {
                    frameInput.History = number == 2 ? 0u : 1u;
                }
                live.Prepare(frameInput);
                Deliver();
                FinishCopy();
                Check(live.Ready());
                var o = live.Output;
                Check((o.DepthLeft != IntPtr.Zero) == (number >= 3));
                S.XRSpaceWarpFrame? warp = null;
                if (number >= 3) warp = new S.XRSpaceWarpFrame {
                    Frame = frame, NearMeters = .1f, FarMeters = 100, Reversed = 1, LeftDraws = 2, RightDraws = 2,
                    DepthLeft = o.DepthLeft, DepthRight = o.DepthRight, MotionLeft = o.MotionLeft,
                    MotionRight = o.MotionRight, Qw = 1, Encoding = 4, VerifiedHistory = 1
                };
                live.XR(S.XRStep.Finish, frame, warp);
                Deliver();
                Check(XR(S.XRPhase.Copying).Outcome == S.XROutcome.Submitted);
                TraceXR("WBLATRP", IntPtr.Zero);
                PixelsXR(1);
                live.XR(S.XRStep.Fence);
                Deliver();
                Check(XR(S.XRPhase.Ready).Transfer == S.Result.Complete);
                LiveTransition(1);
            }
            live.XR(S.XRStep.Stop);
            Deliver();
            XR(S.XRPhase.Closed);
            WarpXR(null);
        }
        else
        {
            live.Start(gen, vr, null, false, false);
            live.Prepare(default(S.MonoInput), true);
            Deliver();
            Check(live.Ready() && live.Output.Tracked == 1 && live.Output.Head.m3 == .75f);
            LiveTransition(0);
            if (mode == "Fault")
            {
                live.Prepare(input);
                HideQueue(1);
                Deliver();
                Throws<InvalidOperationException>(() => live.Ready());
                HideQueue(0);
            }
            else
            {
                Block(1);
                live.Prepare(input);
                Deliver();
                Check(!live.Ready() && !S.TryDrain(false));
                Throws<InvalidOperationException>(() => live.Prepare(input));
                Unblock(1);
                FinishCopy();
                Check(live.Ready());
                var id = new S.Frame { Generation = gen, Number = 1, Revision = 1 };
                live.VR(id, false);
                Deliver();
                FinishCopy();
                live.VR(id, true);
                Deliver();
                FinishCopy();
                Check(S.UgevrD3D12Outcome().Status == S.Submission.Submitted && !S.TryDrain(false));
                if (mode == "Stop")
                {
                    Check(!S.TryDrain(true));
                    Check(S.UgevrD3D12MonoClosedVR(gen + 1) == 0 && S.UgevrD3D12MonoClosedVR(gen) == 1);
                    Check(S.TryDrain(true));
                    live.Dispose();
                    UnityPluginUnload();
                    CheckUnload();
                    Console.WriteLine("Mono D3D12 OpenVR terminal drain without another pose passed.");
                    return;
                }
                Block(2);
                live.Prepare(default(S.MonoInput), true);
                Deliver();
                Check(!S.TryDrain(false));
                Unblock(2);
                FinishCopy();
                Check(S.TryDrain(false));
                input.Left = aux[4]; input.Right = aux[5]; input.Width++;
                live.Prepare(input);
                Deliver();
                FinishCopy();
                Check(live.Ready());
            }
        }
        Check(S.TryDrain(true));
        live.Dispose();
        UnityPluginUnload();
        CheckUnload();
        Console.WriteLine("Mono D3D12 " + mode + " producer, submission and retirement passed.");
    }
}
