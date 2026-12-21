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

        Func<Lease, Owner.Binding, Owner> create = (resources, expected) =>
            new Owner(frame, expected, compositor, resources, () => current,
                token => token == joined, retirement);

        var unqueued = new Lease();
        using (var owner = create(unqueued, binding))
        {
            Throws<InvalidOperationException>(() => create(unqueued, binding).Dispose());
            Check(!Scheduler.Copy(17, unqueued, texture, texture, texture) &&
                  !Scheduler.StartXR(17, compositor, unqueued) &&
                  !unqueued.Released && Graphics.Pending == null);
            owner.Dispose();
            Check(unqueued.Released && !owner.Queue(texture, texture, texture, texture));
        }

        Throws<InvalidOperationException>(() => create(unqueued, binding).Dispose());
        Check(!Scheduler.Copy(17, unqueued, texture, texture, texture));

        var copying = new Lease();
        Check(Scheduler.Copy(17, copying, texture, texture, texture));
        Throws<InvalidOperationException>(() => create(copying, binding).Dispose());
        Check(!copying.Released && Graphics.Pending != null);
        Deliver();
        Check(Scheduler.TryDrain(false) && copying.Released);

        var openxr = new Lease();
        Check(Scheduler.StartXR(17, compositor, openxr));
        Throws<InvalidOperationException>(() => create(openxr, binding).Dispose());
        Check(!Scheduler.Copy(17, openxr, texture, texture, texture) &&
              !openxr.Released && Graphics.Pending != null);
        Deliver();
        Check(Scheduler.TryDrain(false) && openxr.Released);

        var pair = new Lease();
        var accepted = create(pair, binding);
        Check(accepted.Queue(texture, texture, texture, texture));
        Check(!accepted.Queue(texture, texture, texture, texture));
        var mismatched = new Owner.Binding { Device = binding.Device, Queue = binding.Device };
        Throws<InvalidOperationException>(() => create(pair, mismatched).Queue(texture, texture, texture, texture));
        Throws<InvalidOperationException>(() => create(pair, binding).Queue(texture, texture, texture, texture));
        Check(!Scheduler.Copy(17, pair, texture, texture, texture) &&
              !Scheduler.SubmitOpenVR(frame, compositor, pair, texture, texture, texture, texture) &&
              !Scheduler.StartXR(17, compositor, pair) && !pair.Released && Graphics.Pending != null);
        var second = new Lease();
        using (var owner = create(second, binding))
            Check(!owner.Queue(texture, texture, texture, texture) && second.Released && !pair.Released);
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
        Throws<InvalidOperationException>(() => create(pair, binding).Dispose());
        Check(!Scheduler.Copy(17, pair, texture, texture, texture) &&
              !Scheduler.StartXR(17, compositor, pair));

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
        Console.WriteLine("Managed D3D12 OpenVR owner: exact binding, stale frame/queue/compositor, exclusive resource custody, callback rooting and split retirement pass.");
    }
}
