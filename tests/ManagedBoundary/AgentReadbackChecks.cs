using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public enum TextureFormat { RGBA32 }
    public static partial class SystemInfo
    {
        public static bool supportsAsyncGPUReadback => true;
    }
}

namespace UnityEngine.Rendering
{
    // Match the optional Unity signatures, including a boxed value-type request.
    public static class AsyncGPUReadback
    {
        public sealed class Buffer
        {
            public bool Ready, Failed;
            public byte[] Pixels;
            public int Reads;
        }

        public readonly struct RequestState(Buffer buffer)
        {
            public bool done => buffer.Ready;
            public bool hasError => buffer.Failed;
            public ArrayView<T> GetData<T>(int layer = 0)
            {
                if (layer != 0 || !done || hasError || ++buffer.Reads != 1) throw new InvalidOperationException();
                return new ArrayView<T>((T[])(object)buffer.Pixels);
            }
        }

        public readonly struct ArrayView<T>(T[] data)
        {
            public T[] ToArray() => (T[])data.Clone();
        }

        public static Buffer Next;
        public static RequestState Request(Texture source, int mip, TextureFormat format, Action<RequestState> callback)
        {
            if (source == null || mip != 0 || format != TextureFormat.RGBA32 || callback != null)
                throw new ArgumentException();
            return new RequestState(Next);
        }
    }
}

static class AgentReadbackChecks
{
    internal static void Run(Action<bool, string> check)
    {
        check(AgentReadback.Supported, "Async readback resolves the optional Unity surface");
        var target = new RenderTexture();
        var left = new AsyncGPUReadback.Buffer { Pixels = [1, 2, 3, 4] };
        var right = new AsyncGPUReadback.Buffer { Pixels = [5, 6, 7, 8] };
        var frame = new AgentEyeRecorder.Frame { Pixels = new byte[2][] };
        var read = new AgentReadback(frame);
        AsyncGPUReadback.Next = left;
        read.Queue(0, target);
        AsyncGPUReadback.Next = right;
        read.Queue(1, target);
        check(read.Poll() == null && left.Reads == 0, "Never wait for pending GPU work");
        left.Ready = true;
        check(read.Poll() == null && left.Reads == 1, "Copy a completed eye before Unity retires its data");
        left.Pixels[0] = 99;
        right.Ready = true;
        check(read.Poll() == frame && frame.Pixels[0][0] == 1 && frame.Pixels[1][0] == 5,
            "Separate snapshots survive reuse of the same render target");
        var failed = new AgentReadback(new AgentEyeRecorder.Frame { Pixels = new byte[1][] });
        AsyncGPUReadback.Next = new AsyncGPUReadback.Buffer { Ready = true, Failed = true };
        failed.Queue(0, target);
        bool refused = false;
        try { failed.Poll(); } catch (InvalidOperationException) { refused = true; }
        check(refused && AsyncGPUReadback.Next.Reads == 0, "Failed GPU request has no pixels");
        AsyncGPUReadback.Next = null;
    }
}
