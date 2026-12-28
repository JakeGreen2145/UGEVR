using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // One outstanding event per backend. Only the native side retains COM
    // resources, and Unity receives a token that remains harmless after cancellation.
    internal sealed unsafe class D3D11BuiltInShadowBridge : IDisposable
    {
        const string Library = "UgevrD3D11ShadowReuse.dll";
        const int CaptureEvent = 1;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Receipt
        {
            internal long PairId;
            internal int LightInstanceId;
            internal int ObservedWidth, ObservedHeight, ObservedFormat;
            internal int ValidSource, CopySucceeded;

            // DXGI_FORMAT values for the resource, which may be typeless even
            // though the bound depth view is typed.
            internal string DepthFormat
            {
                get
                {
                    switch (ObservedFormat)
                    {
                        case 53: case 55: return "D16_UNorm";
                        case 44: case 45: return "D24_UNorm_S8_UInt";
                        case 39: case 40: return "D32_SFloat";
                        case 19: case 20: return "D32_SFloat_S8_UInt";
                        default: return null;
                    }
                }
            }

            internal int DepthBits => ObservedFormat == 53 || ObservedFormat == 55 ? 16 :
                ObservedFormat == 44 || ObservedFormat == 45 ? 24 : 32;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int UgevrShadow_GetAbiVersion();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr UgevrShadow_GetRenderEventFunc();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr UgevrShadow_GetSimpleRenderEventFunc();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr UgevrShadow_QueueCapture(IntPtr anchor, IntPtr destination, long pairId, int lightId);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int UgevrShadow_ReadReceipt(IntPtr token, Receipt* output);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void UgevrShadow_Reset();

        internal delegate IntPtr QueueCapture(IntPtr anchor, IntPtr destination, long pairId, int lightId);
        internal delegate int ReadReceipt(IntPtr token, Receipt* output);
        internal delegate void IssueEventWithData(CommandBuffer command, IntPtr callback, int eventId, IntPtr data);
        readonly QueueCapture queue;
        readonly ReadReceipt read;
        readonly IssueEventWithData issueWithData;
        readonly Func<RenderTexture, IntPtr> texturePointer, depthPointer;
        readonly IntPtr callback;
        RenderTexture anchor;
        IntPtr pending, queuedTarget;

        static IssueEventWithData BindIssueEventWithData()
        {
            var method = typeof(CommandBuffer).GetMethod("IssuePluginEventAndData",
                new[] { typeof(IntPtr), typeof(int), typeof(IntPtr) });
            return method != null
                ? (IssueEventWithData)Delegate.CreateDelegate(typeof(IssueEventWithData), method)
                : null;
        }

        internal static D3D11BuiltInShadowBridge TryCreate()
        {
            try
            {
                if (IntPtr.Size != 8 || UgevrShadow_GetAbiVersion() != 1) return null;
                var issueWithData = BindIssueEventWithData();
                IntPtr callback = IntPtr.Zero;
                if (issueWithData != null)
                {
                    callback = UgevrShadow_GetRenderEventFunc();
                }
                else if (typeof(CommandBuffer).GetMethod("IssuePluginEvent",
                    new[] { typeof(IntPtr), typeof(int) }) != null)
                {
                    callback = UgevrShadow_GetSimpleRenderEventFunc();
                }
                if (callback == IntPtr.Zero) return null;
                var depth = typeof(RenderTexture).GetMethod("GetNativeDepthBufferPtr", Type.EmptyTypes);
                if (depth == null) return null;
                var getDepth = (Func<RenderTexture, IntPtr>)Delegate.CreateDelegate(typeof(Func<RenderTexture, IntPtr>), depth);
                UgevrShadow_Reset();
                return new D3D11BuiltInShadowBridge(callback, UgevrShadow_QueueCapture, UgevrShadow_ReadReceipt,
                    texture => texture.GetNativeTexturePtr(), getDepth, issueWithData);
            }
            catch { return null; }
        }

        internal D3D11BuiltInShadowBridge(IntPtr callback, QueueCapture queue, ReadReceipt read,
            Func<RenderTexture, IntPtr> texturePointer, Func<RenderTexture, IntPtr> depthPointer)
            : this(callback, queue, read, texturePointer, depthPointer, BindIssueEventWithData())
        {
        }

        internal D3D11BuiltInShadowBridge(IntPtr callback, QueueCapture queue, ReadReceipt read,
            Func<RenderTexture, IntPtr> texturePointer, Func<RenderTexture, IntPtr> depthPointer,
            IssueEventWithData issueWithData)
        {
            this.callback = callback;
            this.queue = queue;
            this.read = read;
            this.texturePointer = texturePointer;
            this.depthPointer = depthPointer;
            this.issueWithData = issueWithData;
        }

        internal bool Record(CommandBuffer command, RenderTexture destination, long pairId, int lightId)
        {
            if (pending != IntPtr.Zero) return false;
            if (anchor == null)
                anchor = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave };
            if (!anchor.IsCreated() && !anchor.Create()) return false;
            IntPtr deviceTexture = texturePointer(anchor);
            IntPtr target = destination != null ? depthPointer(destination) : IntPtr.Zero;
            if (deviceTexture == IntPtr.Zero || (destination != null && target == IntPtr.Zero)) return false;
            pending = queue(deviceTexture, target, pairId, lightId);
            if (pending == IntPtr.Zero) return false;
            queuedTarget = target;
            if (issueWithData != null)
            {
                issueWithData(command, callback, CaptureEvent, pending);
            }
            else
            {
                long rawToken = pending.ToInt64();
                if (rawToken <= 0 || rawToken > int.MaxValue)
                {
                    Cancel();
                    queuedTarget = IntPtr.Zero;
                    return false;
                }
                command.IssuePluginEvent(callback, (int)rawToken);
            }
            return true;
        }

        // A RenderTexture can survive recreation of its underlying resource.
        // Compare identities only. Never pass the saved address back to native code.
        internal bool MatchesDestination(RenderTexture destination)
        {
            return queuedTarget != IntPtr.Zero && depthPointer(destination) == queuedTarget;
        }

        internal bool TryRead(out Receipt receipt)
        {
            receipt = default(Receipt);
            if (pending == IntPtr.Zero) return false;
            Receipt result;
            int status = read(pending, &result);
            if (status == 0)
            {
                // Camera.Render can return ahead of the render thread. Give
                // Unity one synchronization point, then fail closed without spinning.
                texturePointer(anchor);
                status = read(pending, &result);
            }
            if (status != 1) return false;
            pending = IntPtr.Zero;
            receipt = result;
            return true;
        }

        internal void Cancel()
        {
            if (pending == IntPtr.Zero) return;
            try { read(pending, null); }
            finally { pending = IntPtr.Zero; }
        }

        public void Dispose()
        {
            Cancel();
            if (anchor == null) return;
            try { anchor.Release(); }
            finally { UnityEngine.Object.Destroy(anchor); anchor = null; }
        }
    }
}
