using System;
using Ugevr;

static class RuntimePacingChecks
{
    public static void Run(Action<bool,string> check)
    {
        const string flag="-ugevrRuntimePacing";
        check(!new SessionRoute(new[]{"game"}).RequestPacing && new SessionRoute(new[]{"game",flag}).RequestPacing,
              "Parse the legacy runtime pacing switch");
        check(RuntimePacing.Enabled(false,true,true) && !RuntimePacing.Enabled(false,true,false) &&
              !RuntimePacing.Enabled(false,false,true) && RuntimePacing.Enabled(true,false,false),
              "Automatic pacing follows the handoff and opt-out, with explicit legacy override");
        check(new SessionRoute(new[]{"game",flag,"-ugevrOpenXR",@"C:\xr\openxr_loader.dll"}).RequestPacing,
              "OpenXR D3D11 accepts explicit pacing");
        foreach(var args in new[]{new[]{"game",flag,flag},new[]{"game",flag+"=false"},
                                  new[]{"game","-ugevrOpenXRV5",flag}})
        {
            bool refused=false;
            try { new SessionRoute(args); }
            catch(ArgumentException) { refused=true; }
            catch(NotSupportedException) { refused=true; }
            check(refused,"Reject ambiguous pacing requests and unsupported OpenXR variants");
        }

        int cap=30, sync=2, writes=0;
        bool fault=false, refuseRestore=false;
        RuntimePacing Create(int budget) => new RuntimePacing(budget,
            ()=>cap, value=>{writes++; cap=value;},
            ()=>sync, value=>{
                writes++;
                if(refuseRestore && value!=0) return;
                sync=value;
                if(fault && value==0) throw new InvalidOperationException();
            });
        foreach(int budget in new[]{-1,16})
        {
            bool refused=false;
            try { Create(budget); } catch(ArgumentException) { refused=true; }
            check(refused && writes==0,"Require a bounded pose wait before changing pacing");
        }
        var pacing=Create(0);
        check(writes==0 && !pacing.Observe(),"No writes before valid tracking");

        // One second at 1,800 ticks/s. A simulated 90 Hz pose source sets
        // the minimum interval. VSync takes precedence over the fallback cap.
        (int frames,int scaledTicks,int physicsSteps) Simulate()
        {
            int frames=0, scaled=0, steps=0, accumulator=0;
            for(int time=0; time<1800;)
            {
                int desktop=sync>0 ? sync*30 : cap>0 ? 1800/cap : 0;
                int elapsed=Math.Max(20,desktop);
                time+=elapsed;
                frames++;
                scaled+=elapsed/2;
                accumulator+=elapsed/2;
                while(accumulator>=36) { steps++; accumulator-=36; }
            }
            return (frames,scaled,steps);
        }
        check(Simulate()==(30,900,25),"Desktop baseline at half game speed");
        pacing.OnValidPose();
        pacing.OnValidPose();
        check(writes==2 && cap==-1 && sync==0 && Simulate()==(90,900,25),
              "Pose cadence without advancing the simulated clock or physics faster");
        pacing.Suspend();
        check(cap==30 && sync==2 && Simulate()==(30,900,25),"Tracking loss returns desktop pacing");
        cap=45; sync=0;
        pacing.OnValidPose();
        pacing.Disable();
        pacing.Disable();
        check(cap==45 && sync==0 && writes==6 && Simulate()==(45,900,25),
              "Reacquire new desktop values and restore only changed fields once");
        sync=1;
        fault=true;
        bool failed=false;
        try { pacing.OnValidPose(); } catch(InvalidOperationException) { failed=true; }
        check(failed && cap==45 && sync==1,"Rollback both fields when the second setter throws after writing");
        fault=false;
        foreach(int edits in new[]{1,2,3})
        {
            cap=45; sync=1;
            pacing.OnValidPose();
            if((edits&1)!=0) cap=72;
            if((edits&2)!=0) sync=3;
            check(pacing.Observe(),"Detect game edit");
            int before=writes;
            pacing.Suspend();
            pacing.OnValidPose();
            pacing.Disable();
            check(writes==before && cap==((edits&1)!=0 ? 72 : 45) && sync==((edits&2)!=0 ? 3 : 1),
                  "Yield until explicit disable, preserving edits and restoring the untouched field");
        }
        cap=-1; sync=0;
        int previous=writes;
        pacing.OnValidPose();
        pacing.Disable();
        check(writes==previous,"Never claim already unrestricted game values");
        cap=60; sync=1;
        pacing.OnValidPose();
        sync=2;
        pacing.Disable();
        check(cap==60 && sync==2,"Failure teardown preserves an edit before the next observation");
        pacing.OnValidPose();
        refuseRestore=true;
        failed=false;
        try { pacing.Disable(); } catch(InvalidOperationException) { failed=true; }
        check(failed && cap==60 && sync==0,"Report a refused VSync restore and still restore the cap");
        refuseRestore=false;
        pacing.Disable();
        check(sync==2 && cap==60,"Keep the original until a later lifecycle cleanup succeeds");

        // Native pacing ownership callback mirrors acquisition, foreign-edit yield, suspension, failure rollback, and disable.
        var ownershipEvents=new System.Collections.Generic.List<bool>();
        cap=60; sync=1; fault=false; refuseRestore=false;
        var nativePacing=new RuntimePacing(0,
            ()=>cap, value=>{cap=value;},
            ()=>sync, value=>{sync=value; if(fault && value==0) throw new InvalidOperationException();},
            owned=>ownershipEvents.Add(owned));
        check(!nativePacing.Active && ownershipEvents.Count==0,"Native pacing starts unowned");
        nativePacing.OnValidPose();
        check(nativePacing.Active && ownershipEvents.Count==1 && ownershipEvents[0],"Valid pose enables native pacing ownership");
        nativePacing.Suspend();
        check(!nativePacing.Active && ownershipEvents.Count==2 && !ownershipEvents[1],"Suspend releases native pacing ownership");
        nativePacing.OnValidPose();
        sync=2;
        check(nativePacing.Observe() && !nativePacing.Active && !ownershipEvents[ownershipEvents.Count-1],
              "Foreign VSync edit immediately releases native pacing ownership");
        nativePacing.Disable();
        cap=60; sync=1; fault=true;
        bool nativeFaulted=false;
        try { nativePacing.OnValidPose(); } catch(InvalidOperationException) { nativeFaulted=true; }
        check(nativeFaulted && !nativePacing.Active && !ownershipEvents[ownershipEvents.Count-1],
              "Failed acquisition rolls back native pacing ownership");

        // Standalone Frame re-acquisition absorbs boot graphics settings edits (e.g. 60 FPS cap / VSync=1)
        // while retaining the game's new values for clean restoration on disable, bounded to avoid fighting.
        cap=60; sync=0; fault=false; refuseRestore=false;
        var framePacing=new RuntimePacing(0,
            ()=>cap, value=>{cap=value;},
            ()=>sync, value=>{sync=value;},
            reacquireOnForeignEdit: true);
        framePacing.OnValidPose();
        check(cap==-1 && sync==0 && framePacing.Active,"Frame pacing starts unrestricted");
        cap=60; sync=1; // Game applies startup settings after initial splash poses.
        check(!framePacing.Observe() && cap==-1 && sync==0 && framePacing.Active && framePacing.ReacquireCount==1,
              "Frame pacing re-acquires unrestricted pacing after a game boot settings edit");
        framePacing.Disable();
        check(cap==60 && sync==1 && !framePacing.Active && framePacing.ReacquireCount==0,
              "Frame pacing restores the game's updated settings on disable");
        framePacing.OnValidPose();
        for(int i=0; i<16; ++i)
        {
            cap=60;
            check(!framePacing.Observe() && cap==-1,"Bounded re-acquisition absorbs up to 16 startup/menu edits");
        }
        cap=60;
        check(framePacing.Observe() && !framePacing.Active && cap==60,
              "Frame pacing yields cleanly if a game continuously fights pacing beyond the retry bound");
        framePacing.Disable();
    }
}
