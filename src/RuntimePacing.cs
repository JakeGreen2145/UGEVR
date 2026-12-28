using System;

namespace Ugevr
{
    // Unity main thread only. The compositor still owns pose timing.
    internal sealed class RuntimePacing
    {
        const string Option = "-ugevrRuntimePacing";
        readonly Func<int> cap, sync;
        readonly Action<int> setCap, setSync;
        readonly Action<bool> onOwnershipChanged;
        int savedCap, savedSync;
        bool active, ownsCap, ownsSync, yielded;
        internal bool Active { get { return active; } }

        internal static bool Requested(string[] args)
        {
            bool requested=false, unsupportedXR=false;
            for(int i=1; i<args.Length; ++i)
            {
                if(args[i].StartsWith("-ugevrOpenXR",StringComparison.OrdinalIgnoreCase) &&
                   !String.Equals(args[i],"-ugevrOpenXR",StringComparison.OrdinalIgnoreCase)) unsupportedXR=true;
                if(!args[i].StartsWith(Option,StringComparison.OrdinalIgnoreCase)) continue;
                if(requested || !String.Equals(args[i],Option,StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Use "+Option+" once without a value.");
                requested=true;
            }
            if(requested && unsupportedXR) throw new NotSupportedException(Option+" requires OpenVR or OpenXR D3D11.");
            return requested;
        }

        internal static bool Enabled(bool requested,bool steadyStatePose,bool automatic)
        {
            return requested || (steadyStatePose && automatic);
        }

        internal RuntimePacing(int waitMs, Func<int> cap, Action<int> setCap, Func<int> sync, Action<int> setSync,
            Action<bool> onOwnershipChanged = null)
        {
            if(waitMs<0 || waitMs>15)
                throw new ArgumentException("PoseCompletionWaitMs must be from 0 through 15.");
            this.cap=cap; this.setCap=setCap; this.sync=sync; this.setSync=setSync;
            this.onOwnershipChanged=onOwnershipChanged;
        }

        internal void OnValidPose()
        {
            if(active || yielded) return;
            if(ownsCap || ownsSync)
                throw new InvalidOperationException("Previous pacing settings have not been restored.");
            savedCap=cap();
            savedSync=sync();
            active=true;
            try
            {
                // Remove the fallback cap before switching off VSync.
                if(savedCap!=-1) { ownsCap=true; setCap(-1); }
                if(sync()!=savedSync) throw new InvalidOperationException("VSync changed during pacing acquisition.");
                if(savedSync!=0) { ownsSync=true; setSync(0); }
                if(cap()!=-1 || sync()!=0) throw new InvalidOperationException("Unity refused runtime pacing.");
                if(onOwnershipChanged!=null) onOwnershipChanged(true);
            }
            catch
            {
                Release();
                throw;
            }
        }

        // A foreign edit ends the pair of overrides for this activation.
        internal bool Observe()
        {
            if(!active || (cap()==-1 && sync()==0)) return false;
            yielded=true;
            Release();
            return true;
        }

        internal void Suspend()
        {
            Observe();
            Release();
        }

        internal void Disable()
        {
            Release();
            yielded=false;
        }

        void Release()
        {
            active=false;
            try
            {
                if(onOwnershipChanged!=null) onOwnershipChanged(false);
            }
            finally
            {
                try
                {
                    if(ownsSync && sync()==0)
                    {
                        setSync(savedSync);
                        if(sync()==0) throw new InvalidOperationException("VSync restoration was refused.");
                    }
                    ownsSync=false;
                }
                finally
                {
                    if(ownsCap && cap()==-1)
                    {
                        setCap(savedCap);
                        if(cap()==-1) throw new InvalidOperationException("Frame cap restoration was refused.");
                    }
                    ownsCap=false;
                }
            }
        }
    }
}
