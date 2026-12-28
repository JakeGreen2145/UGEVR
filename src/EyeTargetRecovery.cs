using System;

namespace Ugevr
{
    // Render-thread drain does not fence the GPU. Keep the previous allocation
    // reachable and bound the number of retired sets to one per startup.
    internal sealed class EyeTargetRecovery<T> where T : class
    {
        T retired;
        EyeTargetSize retiredSize;
        EyeTargetSize requested;
        ulong drain;
        public T Current { get; private set; }
        public EyeTargetSize Size { get; private set; }
        public bool Pending { get { return requested!=null; } }

        public EyeTargetRecovery(EyeTargetSize size,T targets)
        {
            Size=size ?? throw new ArgumentNullException("size");
            Current=targets ?? throw new ArgumentNullException("targets");
        }

        public bool Request(EyeTargetSize next,bool intact,ulong drainGeneration)
        {
            return Request(next,intact,drainGeneration,false);
        }

        internal bool Request(EyeTargetSize next,bool intact,ulong drainGeneration,bool live)
        {
            if(Pending || drainGeneration==0) throw new InvalidOperationException("Invalid eye target drain request.");
            if(intact && next.Width==Size.Width && next.Height==Size.Height)
            {
                Size=next;
                return false;
            }
            if(retired!=null && !live)
                throw new InvalidOperationException("Eye targets changed again. Restart the player to reclaim retained GPU resources.");
            requested=next;
            drain=drainGeneration;
            return true;
        }

        public void Cancel() { requested=null; drain=0; }

        public bool Complete(ulong acknowledgedGeneration,Func<EyeTargetSize,T> allocate)
        {
            return Complete(acknowledgedGeneration,allocate,null,null);
        }

        internal bool Complete(ulong acknowledgedGeneration,Func<EyeTargetSize,T> allocate,
            Func<T,EyeTargetSize,bool> reusable,Action<T> releaseFenced)
        {
            if(!Pending || acknowledgedGeneration!=drain) return false;
            var next=requested;
            Cancel();
            T replacement=null;
            if(retired!=null)
            {
                if(retiredSize.Width==next.Width && retiredSize.Height==next.Height &&
                    reusable!=null && reusable(retired,next))
                    replacement=retired;
                else
                {
                    if(releaseFenced==null)
                        throw new InvalidOperationException("Previous eye targets are still awaiting a GPU fence.");
                    releaseFenced(retired);
                    retired=null;
                }
            }
            if(replacement==null) replacement=allocate(next);
            if(replacement==null || ReferenceEquals(replacement,Current))
                throw new InvalidOperationException("Replacement eye targets must be a fresh allocation.");
            retiredSize=Size;
            retired=Current;
            Current=replacement;
            Size=next;
            return true;
        }
    }
}
