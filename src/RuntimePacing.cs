using System;

namespace Ugevr
{
    // Unity main thread only. The compositor still owns pose timing.
    internal sealed class RuntimePacing
    {
        readonly Func<int> cap, sync;
        readonly Action<int> setCap, setSync;
        readonly Action<bool> onOwnershipChanged;
        readonly bool reacquireOnForeignEdit;
        int savedCap, savedSync, reacquireCount;
        bool active, ownsCap, ownsSync, yielded;
        internal bool Active { get { return active; } }
        internal int ReacquireCount { get { return reacquireCount; } }

        internal static bool Enabled(bool requested,bool steadyStatePose,bool automatic)
        {
            return requested || (steadyStatePose && automatic);
        }

        internal RuntimePacing(int waitMs, Func<int> cap, Action<int> setCap, Func<int> sync, Action<int> setSync,
            Action<bool> onOwnershipChanged = null, bool reacquireOnForeignEdit = false)
        {
            if(waitMs<0 || waitMs>15)
                throw new ArgumentException("PoseCompletionWaitMs must be from 0 through 15.");
            this.cap=cap; this.setCap=setCap; this.sync=sync; this.setSync=setSync;
            this.onOwnershipChanged=onOwnershipChanged;
            this.reacquireOnForeignEdit=reacquireOnForeignEdit;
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

        // A foreign edit ends the pair of overrides for this activation unless
        // standalone Frame re-acquisition is enabled (for games that apply boot
        // graphics presets like 60 FPS cap / VSync=1 after initial splash poses).
        internal bool Observe()
        {
            if(!active || (cap()==-1 && sync()==0)) return false;
            if(reacquireOnForeignEdit && reacquireCount < 16)
            {
                int curCap = cap();
                int curSync = sync();
                if(curCap != -1) { savedCap = curCap; ownsCap = true; }
                if(curSync != 0) { savedSync = curSync; ownsSync = true; }
                try
                {
                    if(curCap != -1) setCap(-1);
                    if(curSync != 0) setSync(0);
                    if(cap() == -1 && sync() == 0)
                    {
                        ++reacquireCount;
                        return false;
                    }
                }
                catch { }
            }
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
            reacquireCount=0;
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
