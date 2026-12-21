using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Owner = Ugevr.UnityD3D12OpenVROwner;
using Scheduler = Ugevr.UnityD3D12Scheduler;

static partial class Contract
{
    const string OwnerFixture = "UgevrUnityD3D12.dll";
    [DllImport(OwnerFixture)] static extern IntPtr TestCurrent(ulong number, UIntPtr queue);
    [DllImport(OwnerFixture)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool TestRetired(ulong number);
    [DllImport(OwnerFixture)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool TestSubmitted();

    static void OpenVROwner()
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D12;
        var frame = new Scheduler.Frame { Generation = 17, Number = 1, Revision = 4 };
        var binding = Owner.UgevrD3D12OpenVRBinding(frame.Generation);
        Check(binding.Device == new IntPtr(0x100) && binding.Queue == new IntPtr(0x200));
        var texture = new Scheduler.Texture(new IntPtr(1), Scheduler.State.CopySource);
        var compositor = new IntPtr(0x400);
        var current = compositor;
        var joined = IntPtr.Zero;
        bool retired = false;
        int retireCalls = 0;
        Func<Scheduler.Frame, bool> retirement = proof =>
        {
            ++retireCalls;
            return retired && proof.Generation == 17 && proof.Revision == 4 && proof.Number == 1;
        };

        foreach (var wrong in new[] {new Owner.Binding { Device = binding.Queue, Queue = binding.Queue },
                                      new Owner.Binding { Device = binding.Device, Queue = binding.Device }})
        {
            var rejected = new Lease();
            using (var owner = new Owner(frame, wrong, compositor, rejected, () => current,
                token => token == joined, retirement))
                Check(!owner.Queue(texture, texture, texture, texture) && rejected.Released && Graphics.Pending == null);
        }

        var pair = new Lease();
        var accepted = new Owner(frame, binding, compositor, pair, () => current,
            token => token == joined, retirement);
        Check(accepted.Queue(texture, texture, texture, texture));
        Check(!accepted.Queue(texture, texture, texture, texture));
        accepted.Dispose();
        accepted = null;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Check(!pair.Released && !Scheduler.TryDrain(false));
        Check(!TestRetired(1) && retireCalls == 0);
        var command = Deliver();
        Check(TestSubmitted() && !Scheduler.TryDrain(false) && !pair.Released);
        joined = command.Token;
        Check(!Scheduler.TryDrain(false) && !pair.Released && retireCalls == 1);
        Check(!TestRetired(2) && retireCalls == 1);
        retired = true;
        Check(Scheduler.TryDrain(false) && pair.Released && retireCalls == 2);

        foreach (var drift in new[] { "queue", "frame", "compositor", "exception" })
        {
            var stale = new Lease();
            using (var owner = new Owner(frame, binding, compositor, stale,
                () => { if (drift == "exception") throw new ApplicationException(); return current; },
                token => token == joined, retirement))
            {
                Check(owner.Queue(texture, texture, texture, texture));
                if (drift == "queue") Check(TestCurrent(1, new UIntPtr(0x201)) == IntPtr.Zero);
                if (drift == "frame") Check(TestCurrent(2, new UIntPtr(0x200)) == IntPtr.Zero);
                if (drift == "compositor")
                {
                    current = new IntPtr(0x401);
                    Check(TestCurrent(1, new UIntPtr(0x200)) == IntPtr.Zero);
                    current = compositor;
                }
                joined = Deliver().Token;
                Check(!TestSubmitted() && Scheduler.TryDrain(false) && stale.Released);
            }
        }
        Check(retireCalls == 2);
        Console.WriteLine("Managed D3D12 OpenVR owner: exact binding, stale frame/queue/compositor, callback rooting and split retirement pass.");
    }
}
