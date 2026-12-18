using System;

namespace Ugevr
{
    // Render-thread drain does not fence the GPU. Keep the previous allocation
    // reachable and bound the number of retired sets to one per startup.
    internal sealed class EyeTargetRecovery<T> where T : class
    {
        T retired;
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
            if(Pending || drainGeneration==0) throw new InvalidOperationException("Invalid eye target drain request.");
            if(intact && next.Width==Size.Width && next.Height==Size.Height)
            {
                Size=next;
                return false;
            }
            if(retired!=null)
                throw new InvalidOperationException("Eye targets changed again. Restart the player to reclaim retained GPU resources.");
            requested=next;
            drain=drainGeneration;
            return true;
        }

        public void Cancel() { requested=null; drain=0; }

        public bool Complete(ulong acknowledgedGeneration,Func<EyeTargetSize,T> allocate)
        {
            if(!Pending || acknowledgedGeneration!=drain) return false;
            var next=requested;
            Cancel();
            var replacement=allocate(next);
            if(replacement==null || ReferenceEquals(replacement,Current))
                throw new InvalidOperationException("Replacement eye targets must be a fresh allocation.");
            retired=Current;
            Current=replacement;
            Size=next;
            return true;
        }
    }
}
