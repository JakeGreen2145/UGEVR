using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr.Il2Cpp
{
    // Entry for an authored player. The owner supplies the actual SRP context
    // order, retained build verifier, cameras and exclusive target leases.
    internal sealed class SrpD3D12 : ISrpRegistration, ISrpSink
    {
        const string Library = "UgevrSrpD3D12";
        const string Flag = "-ugevr-srp-d3d12";
        enum Step { Boot = 1, Bind, Stage, Abort, Direct, Close }
        enum Status { Pending, Ready, FramePending, Pixels, Aborted, Failed, Closed }

        [StructLayout(LayoutKind.Sequential)]
        struct Request
        {
            internal IntPtr Callback;
            internal int Event;
            internal IntPtr Token;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Proof
        {
            internal ulong Device, Queue, Luid, UnityFence, UnityValue, DirectFence, DirectValue;
            internal ulong Offer, Operation, UnityCompleted, DirectCompleted;
        }

        [DllImport(Library, ExactSpelling = true)] static extern Request SrpPost(Step step);
        [DllImport(Library, ExactSpelling = true)] static extern Status SrpRead(out Proof proof);
        [DllImport(Library, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool SrpOffer(IntPtr left, IntPtr right, uint width, uint height);
        [DllImport(Library, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool SrpConfirmOffer();
        [DllImport(Library, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool SrpCancelOffer();
        [DllImport(Library, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool SrpPixels(uint eye, [Out] byte[] bytes, uint count);
        [DllImport(Library, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool SrpRelease();
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern uint SrpImage(IntPtr path, uint length);

        static SrpD3D12 owner;
        readonly Thread thread = Thread.CurrentThread;
        readonly RetainedApi api;
        readonly string identity;
        SrpCapture capture;
        SrpPair pending;
        RenderTexture left, right;
        IntPtr leftId, rightId;
        bool bootPosted, bindPosted, directPosted, closePosted, detached, failed, delivering;
        Action<CommandBuffer> ordered;
        internal Proof LastProof { get; private set; }
        internal bool UnarmedOfferDiscarded { get; private set; }

        static void Require(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        internal static SrpD3D12 Enable(RetainedApi api, string approvedIdentity, string nativeSha256)
        {
            var args = Environment.GetCommandLineArgs();
            Require(Array.FindAll(args, a => a == Flag).Length == 1, "Require one explicit SRP D3D12 opt-in.");
            Require(!Array.Exists(args, a => a.StartsWith("-gfx-enable-gfx-jobs", StringComparison.OrdinalIgnoreCase) ||
                a.StartsWith("-gfx-enable-native-gfx-jobs", StringComparison.OrdinalIgnoreCase) ||
                a.StartsWith("-gfx-threading-mode", StringComparison.OrdinalIgnoreCase)),
                "Unsupported graphics threading override.");
            Require(owner == null && !Application.isEditor && Application.platform == RuntimePlatform.WindowsPlayer &&
                IntPtr.Size == 8 && Type.GetType("Mono.Runtime") == null && Application.unityVersion == "6000.0.64f1",
                "Require the Unity 6000.0.64f1 Windows x64 IL2CPP player.");
            Require(SystemInfo.graphicsMultiThreaded && SystemInfo.renderingThreadingMode == RenderingThreadingMode.MultiThreaded,
                "Require effective MultiThreaded D3D12 with Graphics Jobs disabled.");
            var live = SrpCapture.Identify(api);
            Require(live == approvedIdentity && live.StartsWith("URP|", StringComparison.Ordinal),
                "Require the approved live URP build and threading identity.");
            var expected = Path.GetFullPath(Path.Combine(Application.dataPath, "Plugins/x86_64/UgevrSrpD3D12.dll"));
            // Resolve the exact installed plugin and verify the reviewed bytes
            // before asking it for a render event.
            using (var file = File.OpenRead(expected))
            using (var sha = SHA256.Create())
            {
                var digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                Require(String.Equals(nativeSha256, digest, StringComparison.OrdinalIgnoreCase),
                    "Native SRP package digest mismatch.");
                const int capacity = 32768;
                var loaded = Marshal.AllocHGlobal(capacity * sizeof(char));
                try
                {
                    uint count = SrpImage(loaded, capacity);
                    Require(count > 0 && count < capacity &&
                        String.Equals(Path.GetFullPath(Marshal.PtrToStringUni(loaded, (int)count)),
                            expected, StringComparison.OrdinalIgnoreCase), "Native SRP image path mismatch.");
                }
                finally { Marshal.FreeHGlobal(loaded); }
            }
            return owner = new SrpD3D12(api, live);
        }

        SrpD3D12(RetainedApi api, string identity) { this.api = api; this.identity = identity; }

        void Owner() { Require(Thread.CurrentThread == thread, "Unity owner thread required."); }

        bool Live()
        {
            try { return !failed && SrpCapture.Identify(api) == identity; }
            catch (Exception) { return false; }
        }

        static void Post(Step step, Action<CommandBuffer> enqueue)
        {
            var request = SrpPost(step);
            Require(request.Callback != IntPtr.Zero && request.Token != IntPtr.Zero, "SRP native event refused.");
            using (var commands = new CommandBuffer())
            {
                commands.IssuePluginEventAndData(request.Callback, request.Event, request.Token);
                enqueue(commands);
            }
        }

        // Poll from the owner outside camera callbacks. No camera hooks attach
        // until the reserved event has verified the original DIRECT queue.
        internal bool Start(long epoch, long revision, Camera a, Camera b, ISrpEyeObserver observer = null)
        {
            Owner();
            Require(capture == null && !detached && Live(), "SRP startup is unavailable.");
            try
            {
                var state = SrpRead(out _);
                Require(state != Status.Failed, "SRP native bootstrap failed.");
                if (state == Status.Ready)
                {
                    capture = new SrpCapture(api, identity, epoch, revision, a, b, this, observer);
                    return true;
                }
                if (!bootPosted)
                {
                    Post(Step.Boot, Graphics.ExecuteCommandBuffer);
                    bootPosted = true;
                }
                else if (!bindPosted)
                {
                    // Bind may refuse while Boot is still queued. The native
                    // progress gate distinguishes delivery from queue ownership.
                    if (SrpCanBind())
                    {
                        Post(Step.Bind, Graphics.ExecuteCommandBuffer);
                        bindPosted = true;
                    }
                }
                return false;
            }
            catch { failed = true; throw; }
        }

        [DllImport(Library, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool SrpCanBind();

        internal void Arm(long time, RenderTexture a, RenderTexture b)
        {
            Owner();
            UnarmedOfferDiscarded = false;
            Require(capture != null && !detached && ReferenceEquals(left, null) && Live(), "SRP pair cannot be armed.");
            Require(a != null && b != null && a.IsCreated() && b.IsCreated(), "Require allocated eye textures.");
            leftId = a.GetNativeTexturePtr();
            rightId = b.GetNativeTexturePtr();
            Require(SrpOffer(leftId, rightId, (uint)a.width, (uint)a.height), "SRP eye offer refused.");
            left = a;
            right = b;
            // Hold both managed and native references before Unity sees either
            // target. An ambiguous partial arm must retain the offer.
            try
            {
                capture.Arm(time, this, a, b, leftId, rightId,
                    () => Require(SrpConfirmOffer(), "Native SRP offer could not be armed."));
            }
            catch
            {
                // Native cancellation checks the reserve has never been
                // confirmed or queued. A partial arm cannot pass this gate.
                failed = true;
                if (SrpCancelOffer())
                {
                    left = right = null;
                    leftId = rightId = IntPtr.Zero;
                    UnarmedOfferDiscarded = true;
                }
                throw;
            }
        }

        // The enqueue delegate records into the original context after the last
        // possible eye write. The host submits that ordered stream before polling.
        internal void Finish(Action<CommandBuffer> enqueue)
        {
            Owner();
            Require(capture != null && ordered == null && enqueue != null && !detached, "Missing SRP context.");
            ordered = enqueue;
            try { capture.Finish(); }
            catch { failed = true; throw; }
            finally { ordered = null; }
        }

        internal void Detach(Action<CommandBuffer> enqueue)
        {
            Owner();
            Require(capture != null && ordered == null && enqueue != null && !delivering, "Missing SRP abort context.");
            detached = true;
            ordered = enqueue;
            try { capture.Dispose(); }
            catch { failed = true; throw; }
            finally { ordered = null; }
        }

        void Stage(SrpPair pair, bool abort)
        {
            Owner();
            Require(pending == null && ordered != null && (abort || pair.Valid), "Invalid SRP frame.");
            pending = pair;
            Require(pair.LeftTarget.IsCreated() && pair.RightTarget.IsCreated() &&
                pair.LeftTarget.GetNativeTexturePtr() == pair.Left && pair.RightTarget.GetNativeTexturePtr() == pair.Right,
                "An original eye allocation changed.");
            Post(abort ? Step.Abort : Step.Stage, ordered);
        }

        public bool Current { get { return Live(); } }
        public bool Matches(RenderTexture texture, IntPtr id)
        {
            return (ReferenceEquals(texture, left) && id == leftId) ||
                (ReferenceEquals(texture, right) && id == rightId);
        }
        public void Submit(SrpPair pair) { Stage(pair, false); }
        public void Aborted(SrpPair pair) { Stage(pair, true); }
        public void Retired()
        {
            Owner();
            Require(!delivering && SrpRelease(), "SRP retirement was not proven.");
            pending = null;
            left = right = null;
            directPosted = false;
        }

        internal bool Pump(Action<SrpPair, Proof, byte[], byte[]> accept)
        {
            Owner();
            Require(!delivering, "SRP pixel delivery cannot reenter the owner.");
            if (pending == null) return false;
            try
            {
                var state = SrpRead(out var proof);
                Require(state != Status.Failed, "SRP custody remains unresolved.");
                if (state == Status.FramePending && !directPosted)
                {
                    Post(Step.Direct, Graphics.ExecuteCommandBuffer);
                    directPosted = true;
                }
                if (state != Status.Pixels && state != Status.Aborted) return false;
                if (state == Status.Pixels && !detached && pending.Valid)
                {
                    Require(accept != null, "A completed eye pair needs a consumer.");
                    var count = checked(pending.Width * pending.Height * 4);
                    var a = new byte[count];
                    var b = new byte[count];
                    Require(SrpPixels(0, a, (uint)count) && SrpPixels(1, b, (uint)count), "SRP readback refused.");
                    delivering = true;
                    try { accept(pending, proof, a, b); }
                    finally { delivering = false; }
                }
                LastProof = proof;
                pending.Retire();
                return true;
            }
            catch { failed = true; throw; }
        }

        // After the managed detach and any final Pump retirement, poll until
        // the render marker unregisters the native device callback.
        internal bool Close()
        {
            Owner();
            Require(detached && pending == null && left == null && !delivering, "SRP close still owns targets.");
            var state = SrpRead(out _);
            Require(state != Status.Failed, "SRP close custody is unresolved.");
            if (state == Status.Closed)
            {
                capture = null;
                return true;
            }
            if (!closePosted && state == Status.Ready)
            {
                Post(Step.Close, Graphics.ExecuteCommandBuffer);
                closePosted = true;
            }
            return false;
        }
    }
}
