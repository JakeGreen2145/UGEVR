using System;

namespace Ugevr
{
    // CullingResults point into Unity's current render context. A handle can
    // only authorize reuse in the outer Render call that produced it.
    internal abstract class SrpCullContext
    {
        sealed class Handle
        {
            public SrpCullContext Owner;
            public long Generation;
            public ulong Token;
        }

        int depth;
        long generation;
        protected bool hasCapture;
        internal Action OnRecorded;

        public bool InRender => depth > 0;
        public bool RightEyeBound { get; private set; }
        public long CrossContextRefusals { get; private set; }
        public long CullCallsSkipped { get; protected set; }

        public void BeginRender()
        {
            if (depth++ == 0)
            {
                ++generation;
                ResetCapture();
            }
        }

        public void EndRender()
        {
            if (depth > 0 && --depth == 0)
            {
                OnRecorded = null;
                ResetCapture();
            }
        }

        public void Close()
        {
            depth = 0;
            OnRecorded = null;
            ResetCapture();
        }

        void ResetCapture()
        {
            RightEyeBound = false;
            hasCapture = false;
            ClearResults();
        }

        protected abstract void ClearResults();

        public bool Capture(ulong token, ref object handle)
        {
            if (token == 0) return false;
            if (!InRender || !hasCapture)
            {
                ++CrossContextRefusals;
                return false;
            }

            var slot = handle as Handle;
            if (slot == null || !ReferenceEquals(slot.Owner, this))
                handle = slot = new Handle { Owner = this };
            slot.Token = token;
            slot.Generation = generation;
            return true;
        }

        public bool Bind(ulong token, object handle)
        {
            var slot = handle as Handle;
            if (token == 0 || slot == null || slot.Token != token || !ReferenceEquals(slot.Owner, this))
                return false;
            if (!InRender || !hasCapture || slot.Generation != generation)
            {
                ++CrossContextRefusals;
                return false;
            }
            RightEyeBound = true;
            return true;
        }

        public void Restore() => RightEyeBound = false;

        public void Release(ref object handle)
        {
            var slot = handle as Handle;
            if (slot != null && ReferenceEquals(slot.Owner, this))
            {
                slot.Owner = null;
                slot.Token = 0;
            }
            handle = null;
        }
    }

    // The pipeline supplies its concrete result type when installing the hook.
    // Value-type results (URP / HDRP 7) stay unboxed; reference-type results
    // (HDRP 14 class HDCullingResults) are cleared to null at the outer render boundary.
    internal sealed class SrpCullContext<T> : SrpCullContext
    {
        T results;

        public void Record(T value)
        {
            if (!InRender || RightEyeBound) return;
            results = value;
            hasCapture = true;
            var callback = OnRecorded;
            if (callback != null)
            {
                OnRecorded = null;
                callback();
            }
        }

        public bool TryReuse(out T value)
        {
            if (!RightEyeBound || !hasCapture)
            {
                value = default(T);
                return false;
            }
            ++CullCallsSkipped;
            value = results;
            return true;
        }

        protected override void ClearResults() => results = default(T);
    }
}
