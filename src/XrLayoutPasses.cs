using System;

namespace Ugevr
{
    // XRLayout.AddPass takes ownership of each XRPass independently. A
    // partially registered multi-pass pair must only release its local tail.
    internal sealed class XrLayoutPasses : IDisposable
    {
        readonly object[] passes;
        readonly Action<object, object> register;
        readonly Action<object> release;
        int count, transferred;
        bool registering;

        internal XrLayoutPasses(bool singlePass, Action<object, object> register, Action<object> release)
        {
            passes = new object[singlePass ? 1 : 2];
            this.register = register;
            this.release = release;
        }

        internal bool Complete => transferred == passes.Length;

        internal void Own(object pass)
        {
            if (pass == null || count == passes.Length || registering || transferred != 0)
                throw new InvalidOperationException("Invalid XR pass ownership.");
            passes[count++] = pass;
        }

        internal void Register(object layout)
        {
            // A second AddCamera callback must not enqueue a borrowed pass twice.
            if (registering || transferred != 0 || count != passes.Length) return;
            registering = true;
            try
            {
                while (transferred < count)
                {
                    register(layout, passes[transferred]);
                    ++transferred;
                }
            }
            finally { registering = false; }
        }

        public void Dispose()
        {
            while (count > 0)
            {
                var pass = passes[--count];
                passes[count] = null;
                if (count >= transferred)
                {
                    try { release(pass); }
                    catch { } // A failed Release must not strand another local pass.
                }
            }
            transferred = 0;
        }
    }
}
