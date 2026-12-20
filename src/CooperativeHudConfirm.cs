using System;
using UnityEngine;

namespace Ugevr
{
    public enum CooperativeHudAction { None, Confirm, Cancel }

    /// <summary>Routes an explicit synthetic action to the currently presented cooperative HUD.</summary>
    public sealed class CooperativeHudConfirm
    {
        readonly CooperativeHudFrames frames;
        readonly bool orderedInput;
        long lastSequence;
        object route;
        bool armed;

        public CooperativeHudConfirm(CooperativeHudFrames frames) : this(frames,false) {}

        /// <summary>Ordered input requires a positive, increasing sequence for the lifetime of this gate.</summary>
        public CooperativeHudConfirm(CooperativeHudFrames frames,bool orderedInput)
        {
            this.frames=frames ?? throw new ArgumentNullException(nameof(frames));
            this.orderedInput=orderedInput;
        }

        /// <summary>Sample on the HUD thread, passing the receipt the host actually displayed.</summary>
        public bool Sample(CooperativeHudFrames.Presentation presented,object source,
                           RenderTexture ordinaryTarget,bool focused,bool down) =>
            SampleAction(presented,source,ordinaryTarget,focused,down,false)==CooperativeHudAction.Confirm;

        /// <summary>Supply both levels on every sample for a host that opts into cancel.</summary>
        public CooperativeHudAction SampleAction(CooperativeHudFrames.Presentation presented,object source,
                                                  RenderTexture ordinaryTarget,bool focused,
                                                  bool confirmDown,bool cancelDown)
        {
            frames.RequireThread();
            return orderedInput?CooperativeHudAction.None:
                Consume(presented,source,ordinaryTarget,focused,confirmDown,cancelDown);
        }

        /// <summary>Ignore duplicate and older samples before observing focus or the composition route.</summary>
        public CooperativeHudAction SampleOrderedAction(long sequence,CooperativeHudFrames.Presentation presented,
                                                         object source,RenderTexture ordinaryTarget,bool focused,
                                                         bool confirmDown,bool cancelDown)
        {
            frames.RequireThread();
            if (!orderedInput || sequence<=lastSequence) return CooperativeHudAction.None;
            lastSequence=sequence;
            return Consume(presented,source,ordinaryTarget,focused,confirmDown,cancelDown);
        }

        CooperativeHudAction Consume(CooperativeHudFrames.Presentation presented,object source,
                                     RenderTexture ordinaryTarget,bool focused,bool confirmDown,bool cancelDown)
        {
            var current=frames.ObserveInputPresentation(source,ordinaryTarget);
            if (!focused || current==null || !ReferenceEquals(current,presented))
            {
                route=null;
                armed=false;
                return CooperativeHudAction.None;
            }
            if (!ReferenceEquals(route,current.Route))
            {
                route=current.Route;
                armed=false;
            }
            if (!confirmDown && !cancelDown)
            {
                armed=true;
                return CooperativeHudAction.None;
            }
            bool accept=armed && confirmDown!=cancelDown;
            armed=false;
            if (!accept) return CooperativeHudAction.None;
            return confirmDown?CooperativeHudAction.Confirm:CooperativeHudAction.Cancel;
        }
    }
}
