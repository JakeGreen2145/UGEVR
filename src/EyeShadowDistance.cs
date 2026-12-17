using System;
using UnityEngine;

namespace Ugevr
{
    // QualitySettings is global, including any nested camera callbacks.
    // Keep the write inside the synchronous scene render and relinquish
    // ownership permanently if the game changes it during that render.
    internal sealed class EyeShadowDistance : IDisposable
    {
        readonly float meters;
        bool active;
        public bool Overridden { get; private set; }
        public float Original { get; private set; }
        public float Applied { get; private set; }

        public EyeShadowDistance(float meters)
        {
            if (!(meters >= 1 && meters <= 10000))
                throw new ArgumentOutOfRangeException("meters");
            this.meters = meters;
        }

        public EyeShadowDistance Begin(double unitsPerMeter)
        {
            if (active) throw new InvalidOperationException("Nested eye shadow adjustment");
            if (Overridden) return null;
            float limit = (float)(meters * unitsPerMeter);
            Applied = Original = QualitySettings.shadowDistance;
            if (!(limit > 0 && limit < Original && Original < float.PositiveInfinity)) return null;
            Applied = limit;
            active = true;
            try
            {
                QualitySettings.shadowDistance = limit;
                if (QualitySettings.shadowDistance != limit)
                    throw new InvalidOperationException("Eye shadow distance was not applied");
                return this;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (!active) return;
            active = false;
            if (QualitySettings.shadowDistance != Applied)
            {
                Overridden = true;
                return;
            }
            QualitySettings.shadowDistance = Original;
            if (QualitySettings.shadowDistance != Original)
                throw new InvalidOperationException("Eye shadow distance restoration failed");
        }
    }
}
