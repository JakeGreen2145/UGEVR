using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Generic;
using System.Reflection;
using FixtureTextures = Ugevr.UnityD3D12FixtureTextures;
using Host = Ugevr.UnityD3D12OpenVRFixtureHost;
using UnityEngine;
using UnityEngine.Rendering;
using Owner = Ugevr.UnityD3D12OpenVROwner;
using Scheduler = Ugevr.UnityD3D12Scheduler;

static partial class Contract
{
    const string OwnerFixture = "UgevrUnityD3D12.dll";
    [DllImport(OwnerFixture)] static extern uint TestPins();
    [DllImport(OwnerFixture)] static extern uint TestAllocations();
    [DllImport(OwnerFixture)] static extern void TestBadAllocation([MarshalAs(UnmanagedType.I1)] bool bad);
    [DllImport(OwnerFixture)] static extern IntPtr TestCurrent(ulong number, UIntPtr queue);
    [DllImport(OwnerFixture)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool TestRetired(ulong number);
    [DllImport(OwnerFixture)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool TestSubmitted();

    static Owner.Callbacks CheckCallbackTable(Owner owner)
    {
        var create = typeof(Owner).GetMethod("CreateCallbacks", BindingFlags.Instance | BindingFlags.NonPublic);
        var table = (Owner.Callbacks)create.Invoke(owner, null);
        var count = 0;
        foreach (var field in typeof(Owner.Callbacks).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            if (!typeof(Delegate).IsAssignableFrom(field.FieldType)) continue;
            var del = (Delegate)field.GetValue(table);
            Check(del != null && del.Method.IsStatic && del.Target == null);
            var annotation = (AOT.MonoPInvokeCallbackAttribute)Attribute.GetCustomAttribute(
                del.Method, typeof(AOT.MonoPInvokeCallbackAttribute));
            Check(annotation != null && annotation.DelegateType == field.FieldType);
            ++count;
        }
        Check(count == 3 && table.Context != IntPtr.Zero);
        return table;
    }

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
        var original = CheckCallbackTable(accepted);
        Check(original.Current(original.Context, frame, binding.Queue) == compositor);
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
        Check(original.Current(original.Context, frame, binding.Queue) == IntPtr.Zero &&
              !original.Joined(original.Context, joined) && !original.Retired(original.Context, frame));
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
                var replacement = CheckCallbackTable(owner);
                Check(replacement.Context != original.Context &&
                      replacement.Current(original.Context, frame, binding.Queue) == IntPtr.Zero &&
                      !replacement.Joined(original.Context, joined) && !replacement.Retired(original.Context, frame));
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
        FixtureHost(frame, compositor);
        AllocationLifetime(frame, compositor);
        PatternReadback(frame);
#if UGEVR_FIXTURE_SCENE
        ParkedOwners(binding, compositor, texture);
#endif
        Console.WriteLine("Managed D3D12 OpenVR owner: static AOT callbacks, stale contexts, exact binding, resource custody, callback lineage and split retirement pass.");
    }
#if UGEVR_FIXTURE_SCENE
    static void ParkedOwners(Owner.Binding binding, IntPtr compositor, Scheduler.Texture texture)
    {
        var firstFrame = new Scheduler.Frame { Generation = 17, Number = 1, Revision = 1 };
        var secondFrame = new Scheduler.Frame { Generation = 17, Number = 2, Revision = 1 };
        var firstLease = new Lease();
        var secondLease = new Lease();
        using (var first = new Owner(firstFrame, binding, compositor, firstLease, () => compositor, _ => false, _ => false))
        using (var second = new Owner(secondFrame, binding, compositor, secondLease, () => compositor, _ => false, _ => false))
        {
            Check(first.Queue(texture, texture, texture, texture));
            var original = CheckCallbackTable(first);
            Check(!Scheduler.ParkWarmup(firstFrame) && !firstLease.Released &&
                  original.Current(original.Context, firstFrame, binding.Queue) == compositor);
            Deliver();
            Check(TestSubmitted() && Scheduler.ParkWarmup(firstFrame) && !firstLease.Released);
            Check(second.Queue(texture, texture, texture, texture));
            var replacement = CheckCallbackTable(second);
            Check(replacement.Current(original.Context, secondFrame, binding.Queue) == IntPtr.Zero &&
                  replacement.Current(replacement.Context, secondFrame, binding.Queue) == compositor);
            Deliver();
            Check(TestSubmitted() && Scheduler.ParkWarmup(secondFrame) && !secondLease.Released && !firstLease.Released);
        }
    }
#endif
    static void FixtureHost(Scheduler.Frame frame, IntPtr compositor)
    {
        var joinedTokens = new HashSet<IntPtr>();
        bool retired = false;
        int wrappers = 0;
        Func<int, Scheduler.Texture> texture = value =>
            new Scheduler.Texture(new IntPtr(value), Scheduler.State.CopySource);
        bool pattern = true;
        Func<int, int, Func<IDisposable>, bool> submit = (left, offset, retain) =>
            Host.Queue(frame, compositor, texture(left), texture(offset), texture(offset + 1), texture(offset + 2),
                       retain, () => compositor, joinedTokens.Contains, proof => retired, pattern);

        Throws<InvalidOperationException>(() => submit(1, 2, () => { ++wrappers; return new Lease(); }));
        Check(wrappers == 0 && TestPins() == 0);
        Host.EnrollIssuer();
        var firstLease = new Lease();
        Lease overlapping = null;
        Func<IDisposable> constructOverlap = () =>
        {
            ++wrappers;
            return overlapping = new Lease();
        };
        Check(submit(1, 2, () =>
        {
            Check(TestPins() == 4);
            ++wrappers;
            Check(!submit(11, 5, constructOverlap) && TestPins() == 4);
            return firstLease;
        }));
        Check(TestPins() == 0 && !submit(11, 5, constructOverlap));
        Check(!submit(1, 1, constructOverlap) && TestPins() == 0);

        Exception wrongThread = null;
        Exception wrongSchedulerThread = null;
        var worker = new Thread(() =>
        {
            try { submit(8, 9, constructOverlap); }
            catch (Exception error) { wrongThread = error; }
            try { Scheduler.Read(); }
            catch (Exception error) { wrongSchedulerThread = error; }
        });
        worker.Start();
        Check(worker.Join(5000) && wrongThread is InvalidOperationException &&
              wrongSchedulerThread is InvalidOperationException && wrappers == 1 && overlapping == null);
        var copy = Deliver();
        Check(Scheduler.Poll());
        var poll = Deliver();
        Check(copy.Token != poll.Token && TestSubmitted());
        joinedTokens.Add(poll.Token);
        Check(!Scheduler.TryDrain(false) && !firstLease.Released);
        joinedTokens.Add(copy.Token);
        Check(!Scheduler.TryDrain(false) && !firstLease.Released);
        Check(!submit(11, 5, constructOverlap) && wrappers == 1);
        retired = true;
        Check(Scheduler.TryDrain(false) && firstLease.Released && overlapping == null);
        pattern = false;
        Check(submit(11, 5, constructOverlap) && TestPins() == 0);
        Check(wrappers == 2);
        joinedTokens.Add(Deliver().Token);
        Check(Scheduler.TryDrain(false) && overlapping.Released);
    }
    static void AllocationLifetime(Scheduler.Frame frame, IntPtr compositor)
    {
        TestBadAllocation(true);
        Throws<InvalidOperationException>(() => FixtureTextures.Allocate(frame.Generation));
        Check(TestAllocations() == 0);
        TestBadAllocation(false);
        Check(FixtureTextures.Allocate(frame.Generation + 1) == null);
        var textures = FixtureTextures.Allocate(frame.Generation);
        Check(textures != null && TestAllocations() == 1);
        var joined = new HashSet<IntPtr>();
        bool retired = false;
        Check(textures.Queue(frame, compositor, () => compositor, joined.Contains, _ => retired));
        textures.Dispose();
        Check(TestAllocations() == 1 && !textures.Queue(frame, compositor, () => compositor, joined.Contains, _ => retired));
        joined.Add(Deliver().Token);
        Check(Scheduler.Poll());
        joined.Add(Deliver().Token);
        Check(!Scheduler.TryDrain(false) && TestAllocations() == 1);
        retired = true;
        Check(Scheduler.TryDrain(false) && TestAllocations() == 0);
        textures.Dispose();
        Check(TestAllocations() == 0);
    }
    static void PatternReadback(Scheduler.Frame frame)
    {
        var textures = FixtureTextures.Allocate(frame.Generation);
        Check(textures != null && textures.Probe(frame));
        byte[] left = new byte[64 * 64 * 4], right = new byte[left.Length];
        ulong expected, observed;
        Check(!Scheduler.UgevrD3D12ReadPattern(ref frame, left, right, (uint)left.Length, out expected, out observed));
        Deliver();
        var stale = frame;
        ++stale.Number;
        Check(!TestSubmitted());
        Check(!Scheduler.UgevrD3D12ReadPattern(ref stale, left, right, (uint)left.Length, out expected, out observed));
        Check(Scheduler.UgevrD3D12ReadPattern(ref frame, left, right, (uint)left.Length, out expected, out observed));
        Check(expected == 7 && observed == 8 && left[0] == 255 && right[1] == 255 && !TestSubmitted());
        Check(Scheduler.TryDrain(false));
        textures.Dispose();
        Check(TestAllocations() == 0);
    }
}
