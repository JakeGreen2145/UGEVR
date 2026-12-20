using System;
using UnityEngine;

namespace Ugevr
{
    public enum CooperativeHudAction { None, Confirm, Cancel }

    /// <summary>Routes an explicit synthetic action to the currently presented cooperative HUD.</summary>
    public sealed class CooperativeHudConfirm
    {
        readonly CooperativeHudFrames frames;
        readonly bool orderedInput, activateOnRelease;
        CooperativeHudAction pending;
        long lastSequence;
        object route;
        bool armed;

        public CooperativeHudConfirm(CooperativeHudFrames frames) : this(frames,false) {}

        /// <summary>Ordered input requires a positive, increasing sequence for the lifetime of this gate.</summary>
        public CooperativeHudConfirm(CooperativeHudFrames frames,bool orderedInput) :
            this(frames,orderedInput,false) {}

        /// <summary>Release activation requires one uninterrupted press on the current route.</summary>
        public CooperativeHudConfirm(CooperativeHudFrames frames,bool orderedInput,bool activateOnRelease)
        {
            this.frames=frames ?? throw new ArgumentNullException(nameof(frames));
            this.orderedInput=orderedInput;
            this.activateOnRelease=activateOnRelease;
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
            if (activateOnRelease && sequence-lastSequence>1) Disarm();
            lastSequence=sequence;
            return Consume(presented,source,ordinaryTarget,focused,confirmDown,cancelDown);
        }

        void Disarm()
        {
            armed=false;
            pending=CooperativeHudAction.None;
        }

        CooperativeHudAction Consume(CooperativeHudFrames.Presentation presented,object source,
                                     RenderTexture ordinaryTarget,bool focused,bool confirmDown,bool cancelDown)
        {
            var current=frames.ObserveInputPresentation(source,ordinaryTarget);
            if (!focused || current==null || !ReferenceEquals(current,presented))
            {
                route=null;
                Disarm();
                return CooperativeHudAction.None;
            }
            if (!ReferenceEquals(route,current.Route))
            {
                route=current.Route;
                Disarm();
            }
            if (!confirmDown && !cancelDown)
            {
                armed=true;
                var released=pending;
                pending=CooperativeHudAction.None;
                return released;
            }
            var action=confirmDown==cancelDown?CooperativeHudAction.None:
                confirmDown?CooperativeHudAction.Confirm:CooperativeHudAction.Cancel;
            bool wasArmed=armed;
            armed=false;
            if (!activateOnRelease) return wasArmed?action:CooperativeHudAction.None;
            if (wasArmed) pending=action;
            else if (pending!=action) pending=CooperativeHudAction.None;
            return CooperativeHudAction.None;
        }
    }
}
