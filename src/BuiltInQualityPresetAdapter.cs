using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    // One transaction per VR session. A game edit permanently relinquishes just
    // that field, even if the game subsequently selects our value again.
    internal sealed class BuiltInQualityPresetAdapter : IDisposable
    {
        sealed class Setting<T>
        {
            readonly Func<T> read;
            readonly Action<T> write;
            readonly T original;
            T applied;
            bool verified;
            internal bool Owned { get; private set; }

            internal Setting(Func<T> read, Action<T> write)
            {
                this.read = read;
                this.write = write;
                original = read();
            }

            internal void Cap(T limit)
            {
                if (Comparer<T>.Default.Compare(original, limit) <= 0 ||
                    !EqualityComparer<T>.Default.Equals(read(), original)) return;

                applied = limit;
                Owned = true;
                write(limit);
                if (!EqualityComparer<T>.Default.Equals(read(), limit))
                    throw new InvalidOperationException("Unity refused a VR quality setting.");
                verified = true;
            }

            internal void Observe()
            {
                if (Owned && verified && !EqualityComparer<T>.Default.Equals(read(), applied)) Owned = false;
            }

            internal void Restore()
            {
                try
                {
                    Observe();
                    if (!Owned) return;
                    // A setter may clamp or throw after a partial mutation.
                    // Until verified, roll back the transaction unconditionally.
                    if (!EqualityComparer<T>.Default.Equals(read(), original)) write(original);
                    Owned = !EqualityComparer<T>.Default.Equals(read(), original);
                }
                catch (Exception) { } // Retry on Dispose without blocking the other fields.
            }
        }

        readonly Setting<int> cascades = new Setting<int>(
            () => QualitySettings.shadowCascades, v => QualitySettings.shadowCascades = v);
        readonly Setting<int> msaa = new Setting<int>(
            () => QualitySettings.antiAliasing, v => QualitySettings.antiAliasing = v);
#if !UGEVR_LIMITED_QUALITY_SETTINGS
        readonly Setting<bool> particles = new Setting<bool>(
            () => QualitySettings.softParticles, v => QualitySettings.softParticles = v);
        readonly Setting<ShadowQuality> shadows = new Setting<ShadowQuality>(
            () => QualitySettings.shadows, v => QualitySettings.shadows = v);
#endif
        readonly Setting<bool> probes = new Setting<bool>(
            () => QualitySettings.realtimeReflectionProbes, v => QualitySettings.realtimeReflectionProbes = v);
        bool started;

        internal bool Dirty =>
#if !UGEVR_LIMITED_QUALITY_SETTINGS
            particles.Owned || shadows.Owned ||
#endif
            cascades.Owned || msaa.Owned || probes.Owned;

        internal void Apply(VrQualityPreset preset)
        {
            if (started) return;
            started = true;
            try
            {
                if (preset == VrQualityPreset.Quality)
                {
                    msaa.Cap(4);
                    return;
                }
                if (preset != VrQualityPreset.Balanced && preset != VrQualityPreset.Performance) return;
                cascades.Cap(2);
                msaa.Cap(preset == VrQualityPreset.Performance ? 0 : 2);
#if !UGEVR_LIMITED_QUALITY_SETTINGS
                particles.Cap(false);
#endif
                if (preset == VrQualityPreset.Performance)
                {
#if !UGEVR_LIMITED_QUALITY_SETTINGS
                    shadows.Cap(ShadowQuality.HardOnly);
#endif
                    probes.Cap(false);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Observe()
        {
            cascades.Observe();
            msaa.Observe();
#if !UGEVR_LIMITED_QUALITY_SETTINGS
            particles.Observe();
            shadows.Observe();
#endif
            probes.Observe();
        }

        public void Dispose()
        {
            started = true;
            probes.Restore();
#if !UGEVR_LIMITED_QUALITY_SETTINGS
            shadows.Restore();
            particles.Restore();
#endif
            msaa.Restore();
            cascades.Restore();
        }
    }
}
