using System;
using UnityEngine;

namespace Ugevr
{
    /// <summary>Routes one synthetic confirm edge to the currently presented cooperative HUD.</summary>
    public sealed class CooperativeHudConfirm
    {
        readonly CooperativeHudFrames frames;
        object route;
        bool armed;

        public CooperativeHudConfirm(CooperativeHudFrames frames)
        {
            this.frames=frames ?? throw new ArgumentNullException(nameof(frames));
        }

        /// <summary>Sample on the HUD thread, passing the receipt the host actually displayed.</summary>
        public bool Sample(CooperativeHudFrames.Presentation presented,object source,
                           RenderTexture ordinaryTarget,bool focused,bool down)
        {
            var current=frames.CurrentPresentation(source,ordinaryTarget);
            if (!focused || frames.Rendering || current==null || !ReferenceEquals(current,presented))
            {
                route=null;
                armed=false;
                return false;
            }
            if (!ReferenceEquals(route,current.Route))
            {
                route=current.Route;
                armed=false;
            }
            if (!down)
            {
                armed=true;
                return false;
            }
            if (!armed) return false;
            armed=false;
            return true;
        }
    }
}
