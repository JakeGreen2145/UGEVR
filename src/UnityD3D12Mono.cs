#if UGEVR_MONO_D3D12
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Valve.VR;

namespace Ugevr
{
    internal static partial class UnityD3D12Scheduler
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct MonoInput
        {
            internal IntPtr Left, Right, DepthLeft, DepthRight, MotionLeft, MotionRight;
            internal uint Width, Height, History;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MonoOutput
        {
            internal Stereo Eyes;
            internal IntPtr DepthLeft, DepthRight, MotionLeft, MotionRight;
            internal HmdMatrix34_t Head;
            internal int Tracked;
        }

        [DllImport(Library, ExactSpelling = true)]
        static extern IntPtr UgevrD3D12MonoOpen(ulong generation, IntPtr queue, IntPtr compositor,
            IntPtr get, IntPtr destroy, int warp);
        [DllImport(Library, ExactSpelling = true)]
        static extern unsafe Request UgevrD3D12MonoPrepare(ulong generation, MonoInput* input, out IntPtr flush);
        [DllImport(Library, ExactSpelling = true)]
        internal static extern int UgevrD3D12MonoClosedVR(ulong generation);
        [DllImport(Library, ExactSpelling = true)]
        static extern int UgevrD3D12MonoRead(ulong generation, out MonoOutput output);

        // Native custody spans the session, including gaps between OpenVR frame
        // leases. Keep a single command buffer, cleared only after delivery.
        internal sealed class Live : IDisposable
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
            [DllImport("kernel32.dll", ExactSpelling = true)]
            static extern IntPtr GetProcAddress(IntPtr module, string name);
            [DllImport("kernel32.dll", ExactSpelling = true)]
            static extern bool FreeLibrary(IntPtr module);

            internal ulong Generation;
            internal MonoOutput Output;
            internal bool Warp;
            internal bool Open { get { return host != IntPtr.Zero; } }
            IntPtr module, host;
            CommandBuffer commands;

            internal void Start(ulong generation, IntPtr compositor, string loader, bool gaze, bool warp)
            {
                RequireIssuer();
                Bind();
                var binding = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(generation);
                if (binding.Device == IntPtr.Zero || binding.Queue == IntPtr.Zero || lease != null || stopping)
                    throw new InvalidOperationException("Unity D3D12 queue unavailable.");
                IntPtr get = IntPtr.Zero, destroy = IntPtr.Zero;
                if (loader != null)
                {
                    if (!OpenXRStartup.ValidPath(loader)) throw new ArgumentException("Invalid OpenXR loader.");
                    module = LoadLibraryExW(loader, IntPtr.Zero, 0x1100);
                    if (module == IntPtr.Zero) throw new InvalidOperationException("OpenXR loader failed.");
                    get = GetProcAddress(module, "xrGetInstanceProcAddr");
                    destroy = GetProcAddress(module, "xrDestroyInstance");
                }
                Attach(generation, binding.Queue, compositor, get, destroy, gaze, warp);
            }

            internal void Attach(ulong generation, IntPtr queue, IntPtr compositor, IntPtr get, IntPtr destroy,
                bool gaze, bool warp)
            {
                RequireIssuer();
                Bind();
                commands = new CommandBuffer { name = "UGEVR D3D12 stereo" };
                Generation = generation;
                host = UgevrD3D12MonoOpen(generation, queue, compositor, get, destroy, warp ? 1 : 0);
                if (!Open) throw new InvalidOperationException("D3D12 session admission failed.");
                if (compositor == IntPtr.Zero) XR(XRStep.Start, gaze: gaze);
            }

            void Begin()
            {
                Enter();
                try
                {
                    if (!Open || lease != null || UgevrD3D12Status().Outstanding)
                        throw new InvalidOperationException("D3D12 render callback still pending.");
                    commands.Clear();
                }
                catch { busy = false; throw; }
            }

            void Issue(Request request, IntPtr flush = default(IntPtr))
            {
                if (request.Callback == IntPtr.Zero) throw new InvalidOperationException("D3D12 request refused.");
                Schedule(commands, request, flush);
                GL.Flush();
            }

            internal unsafe void Prepare(MonoInput input, bool pose = false)
            {
                Begin();
                try
                {
                    IntPtr flush;
                    var request = UgevrD3D12MonoPrepare(Generation, pose ? null : &input, out flush);
                    Issue(request, flush);
                }
                finally { busy = false; }
            }

            internal void VR(Frame frame, bool poll)
            {
                Begin();
                try
                {
                    Issue(poll ? UgevrD3D12Poll(Generation) : UgevrD3D12OpenVR(ref frame, ref Output.Eyes, host));
                }
                finally { busy = false; }
            }

            internal void XR(XRStep step, XRFrame frame = default(XRFrame),
                XRSpaceWarpFrame? warp = null, bool gaze = false)
            {
                Begin();
                try
                {
                    var snapshot = warp.GetValueOrDefault();
                    Issue(gaze ? UgevrD3D12StartXRWithGaze(Generation, step, host) :
                        warp.HasValue ? UgevrD3D12XRFinishWarp(Generation, ref frame, ref Output.Eyes, ref snapshot) :
                        UgevrD3D12XR(Generation, step, ref frame, ref Output.Eyes, step == XRStep.Start ? host : IntPtr.Zero));
                }
                finally { busy = false; }
            }

            internal bool Ready()
            {
                int result = UgevrD3D12MonoRead(Generation, out Output);
                if (result < 0) throw new InvalidOperationException("Unity D3D12 queue or producer fault: " + Read().Result);
                Warp = result == 2;
                return result > 0;
            }

            public void Dispose()
            {
                if (commands != null) commands.Dispose();
                commands = null;
                if (module != IntPtr.Zero) FreeLibrary(module);
                module = host = IntPtr.Zero;
            }
        }
    }
}
#endif
