using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // One shared Unity issuer for all scheduler calls for the lifetime of
    // the loaded x64 plugin. The busy flag detects reentry on that issuer.
    internal static partial class UnityD3D12Scheduler
    {
        internal enum Result
        {
            Ready, Queued, Pending, Complete, InvalidBinding, StaleGeneration, WrongQueue,
            WrongDevice, InvalidTexture, InvalidState, RecordingFailed, SignalFailed, DeviceLost
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Status
        {
            internal ulong Generation;
            internal int EventId;
            internal Result Result;
            // Native bool fields are one byte. Keep the struct blittable for return by value.
            byte outstanding, flight, retirement, ownerPending;
            internal bool OwnerPending { get { return ownerPending != 0; } }
            internal bool Outstanding { get { return outstanding != 0; } }
            internal bool InFlight { get { return flight != 0; } }
            internal bool RetirementRequired { get { return retirement != 0; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Request
        {
            internal IntPtr Callback;
            internal int EventId;
            internal IntPtr Token;
        }

        internal enum State { Common = 0, RenderTarget = 4, PixelShaderResource = 128,
            CopyDest = 1024, CopySource = 2048 }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Texture
        {
            readonly IntPtr resource;
            readonly State state;

            static bool IsKnownState(State value)
            {
                switch (value)
                {
                    case State.Common:
                    case State.RenderTarget:
                    case State.PixelShaderResource:
                    case State.CopyDest:
                    case State.CopySource:
                        return true;
                    default:
                        return false;
                }
            }

            internal Texture(IntPtr pointer, State? knownState)
            {
                if (pointer == IntPtr.Zero || !knownState.HasValue || !IsKnownState(knownState.Value))
                    throw new ArgumentException("A live resource and explicit uniform state are required.");
                resource = pointer;
                state = knownState.Value;
            }

            internal State KnownState { get { return state; } }
            internal IntPtr Pointer { get { return resource; } }

            internal bool Present { get { return resource != IntPtr.Zero; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Stereo
        {
            internal Texture Left, Right, Target, SecondTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Frame
        {
            internal ulong Generation, Number, Revision;
        }

        internal enum Submission { Copy, StaleFrame, Busy, Unavailable, Submitted, Rejected }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Outcome
        {
            internal Frame Frame;
            internal Submission Status;
            internal Result Transfer;
            internal int Left, Right;
        }

        [DllImport(Library, ExactSpelling = true)]
        static extern Request UgevrD3D12OpenVR(ref Frame frame, ref Stereo pair, IntPtr owner);
        [DllImport(Library, ExactSpelling = true)]
        internal static extern Outcome UgevrD3D12Outcome();

        const string Library = "UgevrUnityD3D12.dll";
        [DllImport(Library, ExactSpelling = true)] static extern Status UgevrD3D12Status();
        [DllImport(Library, ExactSpelling = true)] static extern Request UgevrD3D12Copy(ulong generation, ref Stereo pair);
        [DllImport(Library, ExactSpelling = true)] static extern Request UgevrD3D12Poll(ulong generation);
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12Cancel(IntPtr token);
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12Drain([MarshalAs(UnmanagedType.I1)] bool stop);

        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12SyncXRHam();
        [DllImport(Library, ExactSpelling = true)]
        internal static extern int UgevrD3D12ReadXRHam(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12HamUpload(uint eye, [In] float[] xy, uint vertexCount, ulong generation);
        [DllImport(Library, ExactSpelling = true)]
        static extern Request UgevrD3D12HamQueue(uint eye, IntPtr depth, [MarshalAs(UnmanagedType.I1)] bool reversedZ);
        [DllImport(Library, ExactSpelling = true)]
        static extern void UgevrD3D12HamClear();
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12CasIsAvailable();
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12CasFailed();
        [DllImport(Library, ExactSpelling = true)]
        static extern Request UgevrD3D12CasQueuePair(ref Stereo pair, float sharpness, uint leftFlags, uint rightFlags);
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12CancelPass(IntPtr ticket);

        internal static bool SyncXRHam()
        {
            if (stopping) return false;
            try { RequireIssuer(); return UgevrD3D12SyncXRHam(); }
            catch (Exception) { return false; }
        }

        internal static bool HamUpload(uint eye, float[] xy, ulong meshGeneration)
        {
            if (stopping || eye > 1 || xy == null || xy.Length == 0 || xy.Length % 6 != 0 ||
                xy.Length > 65532 * 2 || meshGeneration == 0) return false;
            try
            {
                RequireIssuer();
                return UgevrD3D12HamUpload(eye, xy, (uint)(xy.Length / 2), meshGeneration);
            }
            catch (Exception) { return false; }
        }

        // The caller inserts this one-shot buffer after depth clear, before
        // scene rendering. Cancel the token only if the buffer was discarded.
        internal static bool HamQueue(CommandBuffer commands, uint eye, IntPtr depth, bool reversedZ, out IntPtr ticket)
        {
            ticket = IntPtr.Zero;
            if (stopping || commands == null || eye > 1 || depth == IntPtr.Zero) return false;
            try
            {
                RequireIssuer();
                Bind();
                commands.Clear();
                var request = UgevrD3D12HamQueue(eye, depth, reversedZ);
                if (!RecordPass(commands, request)) return false;
                ticket = request.Token;
                return true;
            }
            catch (Exception) { return false; }
        }

        internal static bool CancelPass(IntPtr discarded)
        {
            try { RequireIssuer(); return discarded != IntPtr.Zero && UgevrD3D12CancelPass(discarded); }
            catch (Exception) { return false; }
        }

        internal static void HamClear()
        {
            try { RequireIssuer(); UgevrD3D12HamClear(); }
            catch (Exception) { }
        }

        static bool RecordPass(CommandBuffer commands, Request request)
        {
            if (request.Callback == IntPtr.Zero || request.Token == IntPtr.Zero) return false;
            try { record(commands, request.Callback, request.EventId, request.Token); }
            catch { CancelPass(request.Token); throw; }
            return true;
        }

        internal static bool CasIsAvailable()
        {
            if (stopping || IntPtr.Size != 8) return false;
            try { RequireIssuer(); Bind(); return UgevrD3D12CasIsAvailable(); }
            catch (Exception) { return false; }
        }

        internal static bool CasFailed()
        {
            if (stopping || IntPtr.Size != 8) return false;
            try { RequireIssuer(); return UgevrD3D12CasFailed(); }
            catch (Exception) { return false; }
        }

        internal static bool CasQueuePair(CommandBuffer commands, ref Stereo pair, float sharpness,
            uint leftFlags, uint rightFlags)
        {
            Enter();
            try
            {
                if (stopping) return false;
                Bind();
                commands.Clear();
                var request = UgevrD3D12CasQueuePair(ref pair, sharpness, leftFlags, rightFlags);
                if (!RecordPass(commands, request)) return false;
                // After handoff the callback may already be running. Never cancel or replay it.
                execute(commands);
                return true;
            }
            finally { busy = false; }
        }

        delegate void Record(CommandBuffer commands, IntPtr callback, int id, IntPtr token);
        static Record record;
        static Action<CommandBuffer> execute;
        static Resources lease;

        // An IDisposable is a one-shot input across Copy, OpenVR and OpenXR,
        // including reservations created before an OpenVR pair is queued.
        // Remember consumed instances without extending their lifetime.
        internal sealed class Resources
        {
            static readonly List<WeakReference> claims = new List<WeakReference>();
            IDisposable value;
            readonly Action releaseCallbackContext;
            internal Action<IntPtr> TicketIssued { get; private set; }

            Resources(IDisposable value, Action releaseCallbackContext, Action<IntPtr> ticketIssued)
            {
                this.value = value;
                this.releaseCallbackContext = releaseCallbackContext;
                TicketIssued = ticketIssued;
            }

            internal static Resources Claim(IDisposable value, Action releaseCallbackContext = null, Action<IntPtr> ticketIssued = null)
            {
                if (value == null) throw new ArgumentNullException("resources");
                lock (claims)
                {
                    for (int i = claims.Count - 1; i >= 0; --i)
                    {
                        var claimed = claims[i].Target;
                        if (ReferenceEquals(claimed, value)) return null;
                        if (claimed == null) claims.RemoveAt(i);
                    }
                    var release = new Resources(value, releaseCallbackContext, ticketIssued);
                    claims.Add(new WeakReference(value));
                    return release;
                }
            }

            internal bool Held { get { return value != null; } }

            internal void Dispose()
            {
                IDisposable previous;
                lock (claims)
                {
                    previous = value;
                    value = null;
                }
                if (previous == null) return;
                try { previous.Dispose(); }
                finally { ReleaseCallbacks(); }
            }

            internal void ReleaseCallbacks()
            {
                if (releaseCallbackContext != null) releaseCallbackContext();
            }
        }

        static ulong ownerGeneration;
        static IntPtr token;
        static bool busy, stopping, xrActive;
        static Thread issuer;

        internal static void RequireIssuer()
        {
            var current = Thread.CurrentThread;
            var bound = Interlocked.CompareExchange(ref issuer, current, null);
            if (bound != null && bound != current)
                throw new InvalidOperationException("Wrong Unity D3D12 issuer.");
        }

        static void Enter()
        {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Requires x64.");
            RequireIssuer();
            if (busy) throw new InvalidOperationException("Reentrant D3D12 scheduling.");
            busy = true;
        }

        static void Bind()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                throw new NotSupportedException("Requires Unity D3D12.");
            if (record != null) return;
            var issue = typeof(CommandBuffer).GetMethod("IssuePluginEventAndData",
                new[] { typeof(IntPtr), typeof(int), typeof(IntPtr) });
            var run = typeof(Graphics).GetMethod("ExecuteCommandBuffer", new[] { typeof(CommandBuffer) });
            if (issue == null || issue.IsStatic || run == null || !run.IsStatic ||
                issue.ReturnType != typeof(void) || run.ReturnType != typeof(void))
                throw new NotSupportedException("Requires Unity command-buffer event data and immediate execution.");
            execute = (Action<CommandBuffer>)Delegate.CreateDelegate(typeof(Action<CommandBuffer>), run);
            record = (Record)Delegate.CreateDelegate(typeof(Record), issue);
        }

        static void Release()
        {
            token = IntPtr.Zero;
            ownerGeneration = 0;
            xrActive = false;
            var previous = lease;
            lease = null;
            if (previous != null) previous.Dispose();
        }

        internal static Status Read()
        {
            Enter();
            try
            {
                var status = UgevrD3D12Status();
                if (!status.OwnerPending && !status.Outstanding && !status.InFlight && !status.RetirementRequired) Release();
                return status;
            }
            finally { busy = false; }
        }

        // Set before recording so even an exception from Execute leaves an identifiable ticket.
        internal static IntPtr LastToken { get { return token; } }

        static bool Schedule(CommandBuffer commands, Request request, IntPtr flush = default(IntPtr))
        {
            token = request.Token;
            try
            {
                if (lease != null && lease.TicketIssued != null) lease.TicketIssued(token);
                record(commands, request.Callback, request.EventId, token);
                if (flush != IntPtr.Zero) record(commands, flush, request.EventId, token);
            }
            catch
            {
                // Our private command buffer has never been handed to Unity for execution.
                // The OpenVR owner still needs this identity to attest callback quiescence.
                UgevrD3D12Cancel(token);
                throw;
            }
            try { execute(commands); }
            catch
            {
                // Execution may already have started. Never replay or infer discard.
                stopping = true;
                throw;
            }
            return true;
        }

        // A fresh resource claim transfers even on refusal or recording failure.
        internal static bool Copy(ulong generation, IDisposable resources, Texture left, Texture right,
            Texture target, Texture? secondTarget = null)
        {
            RequireIssuer();
            return Start(new Frame { Generation = generation }, Resources.Claim(resources), left, right,
                target, secondTarget, IntPtr.Zero, null);
        }

        internal static bool SubmitOpenVR(Frame frame, IntPtr owner, IDisposable resources,
            Texture left, Texture right, Texture first, Texture second)
        {
            RequireIssuer();
            return SubmitOwnedOpenVR(frame, owner, Resources.Claim(resources), left, right, first, second);
        }

        // All frame producers share admission, resource transfer and retirement.
        // Only the native request differs. Bind once, outside the frame loop.
        internal delegate Request FrameRequest(ref Frame frame, ref Stereo pair, IntPtr owner);
        static readonly FrameRequest openVR = UgevrD3D12OpenVR;

        internal static bool SubmitOwnedOpenVR(Frame frame, IntPtr owner, Resources resources,
            Texture left, Texture right, Texture first, Texture second, FrameRequest submit = null)
        {
            return Start(frame, resources, left, right, first, second, owner, submit ?? openVR);
        }

        static bool Start(Frame frame, Resources resources, Texture left, Texture right,
            Texture target, Texture? secondTarget, IntPtr owner, FrameRequest submit)
        {
            ulong generation = frame.Generation;
            if (resources == null || !resources.Held || ReferenceEquals(resources, lease)) return false;
            try { Enter(); }
            catch
            {
                resources.Dispose(); // No native request or Unity callback was issued.
                throw;
            }
            try
            {
                if (stopping || lease != null || generation == 0 || !left.Present || !right.Present ||
                    !target.Present || (secondTarget.HasValue && !secondTarget.Value.Present)) return false;
                Bind();
                var pair = new Stereo { Left = left, Right = right, Target = target,
                    SecondTarget = secondTarget.GetValueOrDefault() };
                using (var commands = new CommandBuffer())
                {
                    var request = submit == null ? UgevrD3D12Copy(generation, ref pair) :
                        submit(ref frame, ref pair, owner);
                    if (request.Callback == IntPtr.Zero) return false;
                    lease = resources;
                    resources = null;
                    ownerGeneration = generation;
                    return Schedule(commands, request);
                }
            }
            finally
            {
                try { if (resources != null) resources.Dispose(); }
                finally { busy = false; }
            }
        }

        internal static bool Poll()
        {
            Enter();
            try
            {
                if (stopping || xrActive || lease == null) return false;
                Bind();
                using (var commands = new CommandBuffer())
                {
                    var request = UgevrD3D12Poll(ownerGeneration);
                    return request.Callback != IntPtr.Zero && Schedule(commands, request);
                }
            }
            finally { busy = false; }
        }

        // Only with external proof that this exact command stream cannot deliver the event.
        internal static bool CancelDiscarded(IntPtr discarded)
        {
            Enter();
            try
            {
                if (discarded == IntPtr.Zero || discarded != token || !UgevrD3D12Cancel(discarded)) return false;
                // Release clears the identity after owner and GPU retirement.
                return true;
            }
            finally { busy = false; }
        }

        // Requires exclusive access to retired queues. Success does not join Unity callbacks.
        internal static bool TryDrain(bool stop)
        {
            Enter();
            try
            {
                stopping |= stop;
                if (!UgevrD3D12Drain(stopping)) return false;
                Release();
                return true;
            }
            finally { busy = false; }
        }
    }
}
