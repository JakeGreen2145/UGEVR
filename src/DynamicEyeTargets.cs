using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class EyeTargetSet
    {
        internal readonly RenderTexture[] Eyes = new RenderTexture[2];
        internal readonly RenderTexture[] BeforeUi = new RenderTexture[2];
        internal readonly RenderTexture[] Uncropped = new RenderTexture[2];
        internal RenderTexture Opaque;

        // The bridge owns a revision of the base pair from WaitGetPoses through
        // Submit (including a prefetched wait). The scaled pair stays out of that lease.
        internal void ResolveTo(EyeTargetSet submission)
        {
            if (ReferenceEquals(this, submission)) return;
            var previous = RenderTexture.active;
            bool write = GL.sRGBWrite;
            try
            {
                for (int i = 0; i < 2; ++i)
                {
                    GL.sRGBWrite = submission.Eyes[i].sRGB;
                    Graphics.Blit(Eyes[i], submission.Eyes[i], new Vector2(1, 1), new Vector2(0, 0));
                }
            }
            finally
            {
                try { RenderTexture.active = previous; }
                finally { GL.sRGBWrite = write; }
            }
        }
    }

    // Feedback may only stage a request. The OpenVR producer selects the entire
    // set once, between completed submit and the next pose, never in an eye scope.
    internal sealed class DynamicEyeTargets : ISrpRenderScaleSink, IDisposable
    {
        const long PoolBudget = 192L * 1024 * 1024;
        readonly SrpStereoDynamicResolutionConfig bounds;
        readonly Func<EyeTargetSize, EyeTargetSet> allocate;
        readonly Action<EyeTargetSet> release;
        readonly int bytesPerPixel;
        struct Level
        {
            internal float Scale;
            internal EyeTargetSize Size;
            internal EyeTargetSet Targets;
        }

        // 0.50 .. 1.50 in 0.05 steps plus non-grid endpoints.
        readonly Level[] levels = new Level[23];
        int count, selected = -1;
        bool pooled;
        float requested = 1;
        EyeTargetSize basis;
        internal EyeTargetSet Current => selected < 0 ? null : levels[selected].Targets;
        internal EyeTargetSize Size => selected < 0 ? basis : levels[selected].Size;

        internal DynamicEyeTargets(SrpStereoDynamicResolutionConfig bounds, int bytesPerPixel,
            Func<EyeTargetSize, EyeTargetSet> allocate, Action<EyeTargetSet> release)
        {
            this.bounds = bounds;
            this.bytesPerPixel = bytesPerPixel;
            this.allocate = allocate;
            this.release = release;
        }

        public bool IsAvailable { get; private set; } = true;
        public bool TryReadScale(out float scale) { scale = requested; return IsAvailable; }
        public bool TryWriteScale(float scale)
        {
            if (!IsAvailable || !SrpStereoDynamicResolutionConfig.IsFinite(scale) ||
                (scale != 1 && (scale < bounds.MinScale || scale > bounds.MaxScale))) return false;
            requested = scale;
            return true;
        }

        void Add(float scale, int maximum)
        {
            if (scale == 1 || (count > 0 && levels[count - 1].Scale == scale)) return;
            var size = new EyeTargetSize(basis, scale, bounds.MinScale, bounds.MaxScale, maximum);
            if (size.Width == basis.Width && size.Height == basis.Height) return;
            levels[count++] = new Level { Scale = scale, Size = size };
        }

        void Prepare(EyeTargetSize size, int maximum)
        {
            Clear();
            basis = size;
            Add(bounds.MinScale, maximum);
            for (int i = 10; i <= 30; ++i)
            {
                float scale = i / 20f;
                if (scale > bounds.MinScale && scale < bounds.MaxScale) Add(scale, maximum);
            }
            Add(bounds.MaxScale, maximum);
            long bytes = 0;
            for (int i = 0; i < count; ++i)
                bytes += (long)levels[i].Size.Width * levels[i].Size.Height * bytesPerPixel;
            // Large launch scales and diagnostic copies can make the full ladder
            // impractical. In that case keep only the selected level between steps.
            pooled = bytes <= PoolBudget;
            if (!pooled) return;
            try
            {
                for (int i = 0; i < count; ++i) levels[i].Targets = allocate(levels[i].Size);
            }
            catch
            {
                Clear();
                throw;
            }
        }

        internal void BeginPair(EyeTargetSize size, int maximum)
        {
            if (!IsAvailable) return;
            if (basis != size) Prepare(size, maximum);
            int next = -1;
            float distance = requested == 1 || bounds.MaxScale >= 1 ? Math.Abs(1 - requested) : float.MaxValue;
            for (int i = 0; i < count && distance > 0; ++i)
            {
                float delta = Math.Abs(levels[i].Scale - requested);
                if (delta < distance) { next = i; distance = delta; }
            }
            if (selected == next) return;
            if (next >= 0 && levels[next].Targets == null)
                levels[next].Targets = allocate(levels[next].Size);
            int old = selected;
            selected = next;
            if (!pooled && old >= 0) Release(old);
        }

        void Release(int index)
        {
            var set = levels[index].Targets;
            levels[index].Targets = null;
            if (set != null) release(set);
        }

        void Clear()
        {
            selected = -1;
            for (int i = 0; i < count; ++i) Release(i);
            count = 0;
            basis = null;
        }

        public void Dispose()
        {
            IsAvailable = false;
            requested = 1;
            Clear();
        }
    }
}
