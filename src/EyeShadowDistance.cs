using System;
using UnityEngine;

namespace Ugevr
{
    // QualitySettings is global, including any nested camera callbacks.
    // Keep the write inside the synchronous scene render and relinquish
    // ownership permanently if the game changes it during that render.
    internal sealed class EyeShadowDistance : IDisposable
    {
        readonly float meters, rightMeters;
        bool active;
        public bool Overridden { get; private set; }
        public float Original { get; private set; }
        public float Applied { get; private set; }

        public EyeShadowDistance(float meters, float builtInRightMeters = 0)
        {
            if (!EyeShadowCap.Valid(meters) && (meters != 0 || builtInRightMeters == 0))
                throw new ArgumentOutOfRangeException("meters");
            if (builtInRightMeters != 0 && !EyeShadowCap.Valid(builtInRightMeters))
                throw new ArgumentOutOfRangeException("builtInRightMeters");
            this.meters = meters;
            rightMeters = builtInRightMeters;
        }

        public EyeShadowDistance Begin(double unitsPerMeter, int eye = 0)
        {
            if (active) throw new InvalidOperationException("Nested eye shadow adjustment");
            if (Overridden) return null;
            // One owner for both caps so a foreign edit relinquishes both.
            float cap = meters;
            if (eye == 1 && rightMeters > 0 && (cap == 0 || rightMeters < cap) &&
                UnityPipelineAccess.GetPipeline != null && UnityPipelineAccess.GetPipeline() == null)
                cap = rightMeters;
            if (cap == 0) return null;
            Applied = Original = QualitySettings.shadowDistance;
            float limit = EyeShadowCap.DuringDraw(cap, unitsPerMeter, Original);
            if (!(limit < Original)) return null;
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
