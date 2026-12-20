using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    /// <summary>Publishes only complete cooperative HUD draws for the current host route.</summary>
    public sealed class CooperativeHudFrames
    {
        public sealed class Presentation
        {
            public RenderTexture Texture { get; private set; }
            internal readonly object Route;

            internal Presentation(RenderTexture texture,object route)
            {
                Texture=texture;
                Route=route;
            }
        }

        readonly RenderTexture[] buffers;
        readonly CooperativeImguiCapture[] captures;
        readonly int ownerThread=Thread.CurrentThread.ManagedThreadId;
        object source;
        RenderTexture ordinary;
        Presentation published;
        bool rendering,drawInvalidated;

        public CooperativeHudFrames(RenderTexture first,RenderTexture second,Action<RenderTexture> draw)
        {
            if (!Compatible(first,second))
                throw new ArgumentException("HUD recovery needs two distinct, matching live private targets.");
            buffers=new[]{first,second};
            captures=new[]{new CooperativeImguiCapture(first,draw),new CooperativeImguiCapture(second,draw)};
        }

        /// <summary>Observe the active route on every pass. An ordinary pass never draws.</summary>
        public bool Render(bool privatePass,object activeSource,RenderTexture ordinaryTarget)
        {
            RequireIdle();
            ObserveRoute(activeSource,ordinaryTarget);
            if (!ValidRoute())
            {
                published=null;
                if (privatePass) throw new InvalidOperationException("HUD capture route lost its source or target.");
                return false;
            }
            if (!privatePass) return false;

            // Never clear or draw into the currently published texture.
            int candidate=published!=null && published.Texture==buffers[0]?1:0;
            drawInvalidated=false;
            rendering=true;
            try
            {
                captures[candidate].Render(true,ordinary);
                if (drawInvalidated || !ValidRoute())
                    throw new InvalidOperationException("HUD capture route changed during rendering.");
                published=new Presentation(buffers[candidate],published==null?new object():published.Route);
                return true;
            }
            finally
            {
                rendering=false;
                if (!ValidRoute()) published=null;
            }
        }

        /// <summary>Read on the owning thread. Use synchronously before another render or reset.</summary>
        public RenderTexture Current(object activeSource,RenderTexture ordinaryTarget) =>
            CurrentPresentation(activeSource,ordinaryTarget)?.Texture;

        /// <summary>Identify the exact completed frame selected by the host for display.</summary>
        public Presentation CurrentPresentation(object activeSource,RenderTexture ordinaryTarget)
        {
            RequireThread();
            if (!ValidRoute())
            {
                published=null;
                if (rendering) drawInvalidated=true;
            }
            return ReferenceEquals(source,activeSource) && ReferenceEquals(ordinary,ordinaryTarget)?published:null;
        }

        internal Presentation ObserveInputPresentation(object activeSource,RenderTexture ordinaryTarget)
        {
            RequireThread();
            if (rendering) return null;
            ObserveRoute(activeSource,ordinaryTarget);
            return CurrentPresentation(activeSource,ordinaryTarget);
        }

        void ObserveRoute(object activeSource,RenderTexture ordinaryTarget)
        {
            if (ReferenceEquals(source,activeSource) && ReferenceEquals(ordinary,ordinaryTarget)) return;
            published=null;
            source=activeSource;
            ordinary=ordinaryTarget;
        }

        /// <summary>Retire the exact frame withdrawn from composition between draws.</summary>
        public bool RetirePresentation(Presentation presented)
        {
            RequireIdle();
            if (presented==null || !ReferenceEquals(published,presented)) return false;
            published=null;
            return true;
        }

        /// <summary>Revokes the visible frame before focus loss, teardown, or target recreation.</summary>
        public void Reset()
        {
            RequireIdle();
            published=null;
            source=null;
            ordinary=null;
        }

        bool ValidRoute() => source!=null && ordinary!=null && ordinary.IsCreated() &&
            ordinary!=buffers[0] && ordinary!=buffers[1] && Compatible(buffers[0],buffers[1]);

        static bool Compatible(RenderTexture first,RenderTexture second) =>
            first!=null && second!=null && first!=second &&
            first.IsCreated() && second.IsCreated() && first.width>0 && first.height>0 &&
            first.width==second.width && first.height==second.height &&
            first.format==second.format && first.sRGB==second.sRGB;

        internal void RequireThread()
        {
            if (Thread.CurrentThread.ManagedThreadId!=ownerThread)
                throw new InvalidOperationException("HUD frames require their owning thread.");
        }

        void RequireIdle()
        {
            RequireThread();
            if (rendering) throw new InvalidOperationException("HUD frame updates cannot be reentrant.");
        }
    }
}
