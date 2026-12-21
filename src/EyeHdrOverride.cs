using System;
using UnityEngine;

namespace Ugevr
{
    // One owner per startup. A game callback taking control ends the opt-in.
    internal sealed class EyeHdrOverride
    {
        const string Option = "-ugevrDisableEyeHDR";
        int leaseId;
        bool active, refused;

        internal static bool Requested(string[] args)
        {
            bool requested = false, openXR = false;
            for (int i = 1; i < args.Length; ++i)
            {
                if (args[i].StartsWith("-ugevrOpenXR", StringComparison.OrdinalIgnoreCase)) openXR = true;
                if (!args[i].StartsWith(Option, StringComparison.OrdinalIgnoreCase)) continue;
                if (requested || !String.Equals(args[i], Option, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Use " + Option + " once without a value.");
                requested = true;
            }
            if (requested && openXR) throw new NotSupportedException(Option + " is unavailable with OpenXR.");
            return requested;
        }

        internal EyeHdrOverride(bool preset, bool stack, bool pipelineAdapter, bool temporalAdapter)
        {
            if (preset || stack || pipelineAdapter || temporalAdapter || !ViewmodelPass.BuiltIn)
                throw new NotSupportedException(Option + " requires Built-in OpenVR without game/render presets, stacks, pipeline or temporal adapters.");
        }

        internal Draw Begin(Camera camera)
        {
            if (active || refused || camera == null || !ViewmodelPass.BuiltIn)
                throw new InvalidOperationException(Option + " cannot acquire the Built-in scene camera.");
            int id = unchecked(++leaseId);
            var draw = new Draw(this, camera, camera.allowHDR, id);
            active = true;
            try
            {
                if (draw.Changed) camera.allowHDR = false;
                if (camera == null || camera.allowHDR)
                    throw new InvalidOperationException(Option + " failed to disable scene HDR.");
                return draw;
            }
            catch
            {
                refused = true;
                draw.Dispose();
                throw;
            }
        }

        internal struct Draw : IDisposable
        {
            readonly EyeHdrOverride owner;
            readonly Camera camera;
            readonly int leaseId;
            internal readonly bool Changed;

            internal Draw(EyeHdrOverride owner, Camera camera, bool changed, int leaseId)
            {
                this.owner = owner;
                this.camera = camera;
                this.leaseId = leaseId;
                Changed = changed;
            }

            public void Dispose()
            {
                var current = owner;
                if (current == null || !current.active || current.leaseId != leaseId) return;
                try
                {
                    if (camera == null || camera.allowHDR)
                    {
                        if (!current.refused)
                            throw new InvalidOperationException(Option + " lost scene camera or HDR ownership. Leaving game settings untouched.");
                        return;
                    }
                    if (Changed)
                    {
                        camera.allowHDR = true;
                        if (camera == null || !camera.allowHDR)
                            throw new InvalidOperationException(Option + " could not restore scene HDR.");
                    }
                }
                catch
                {
                    current.refused = true;
                    throw;
                }
                finally { current.active = false; }
            }
        }
    }
}
