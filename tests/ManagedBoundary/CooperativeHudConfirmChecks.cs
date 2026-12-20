using System;
using System.Collections.Generic;
using System.IO;
using Ugevr;
using UnityEngine;

internal static class CooperativeHudConfirmChecks
{
    internal static void Run(Action<bool,string> check,string evidence=null)
    {
        var first=new RenderTexture {width=16,height=12};
        var second=new RenderTexture {width=16,height=12};
        var ordinary=new RenderTexture {width=16,height=12};
        var otherTarget=new RenderTexture {width=16,height=12};
        var source=new object();
        var otherSource=new object();
        var trace=new List<string>();
        var previous=RenderTexture.active;
        var previousCamera=Camera.current;
        Action draw=null;
        var frames=new CooperativeHudFrames(first,second,_ => draw?.Invoke());
        var confirm=new CooperativeHudConfirm(frames);

        void Sample(string name,bool expected,CooperativeHudFrames.Presentation presented,bool down,
                    bool focused=true,object activeSource=null,RenderTexture target=null)
        {
            bool accepted=confirm.Sample(presented,activeSource ?? source,target ?? ordinary,focused,down);
            check(accepted==expected,name);
            trace.Add(name+" "+(accepted?"1":"0"));
        }

        try
        {
            Camera.current=null;
            RenderTexture.active=ordinary;
            Sample("no-frame-neutral",false,null,false);
            frames.Render(true,source,ordinary);
            var initial=frames.CurrentPresentation(source,ordinary);
            Sample("open-held",false,initial,true);
            Sample("open-neutral",false,initial,false);
            Sample("first-press",true,initial,true);
            Sample("held-tail",false,initial,true);
            Sample("before-failure-neutral",false,initial,false);
            draw=() => {throw new InvalidOperationException("controlled replacement failure");};
            bool failed=false;
            try {frames.Render(true,source,ordinary);}
            catch(InvalidOperationException error) when(error.Message=="controlled replacement failure") { failed=true; }
            check(failed && ReferenceEquals(frames.CurrentPresentation(source,ordinary),initial),
                "failed draw preserves the exact presented receipt as well as its texture");
            Sample("retained-press",true,initial,true);
            draw=null;
            frames.Render(true,source,ordinary);
            var replacement=frames.CurrentPresentation(source,ordinary);
            Sample("replaced-stale",false,initial,true);
            Sample("replaced-held",false,replacement,true);
            Sample("replaced-neutral",false,replacement,false);
            frames.Render(true,source,ordinary);
            var reused=frames.CurrentPresentation(source,ordinary);
            check(reused.Texture==initial.Texture && !ReferenceEquals(reused,initial),
                "a reused backing texture gets a distinct presentation receipt");
            Sample("continuous-route-press",true,reused,true);
            Sample("reused-stale",false,initial,true);
            Sample("focus-off",false,reused,false,false);
            Sample("focus-return-held",false,reused,true);
            Sample("focus-neutral",false,reused,false);
            Sample("focus-press",true,reused,true);

            Sample("before-draw-neutral",false,reused,false);
            draw=() => Sample("in-draw-denied",false,reused,true);
            frames.Render(true,source,ordinary);
            draw=null;
            var afterDraw=frames.CurrentPresentation(source,ordinary);
            Sample("after-draw-held",false,afterDraw,true);
            Sample("before-reset-neutral",false,afterDraw,false);
            frames.Reset();
            frames.Render(true,source,ordinary);
            var afterReset=frames.CurrentPresentation(source,ordinary);
            Sample("reset-same-route-held",false,afterReset,true);
            Sample("reset-neutral",false,afterReset,false);

            frames.Render(false,otherSource,ordinary);
            Sample("source-lost",false,afterReset,true);
            frames.Render(true,otherSource,ordinary);
            var other=frames.CurrentPresentation(otherSource,ordinary);
            Sample("source-return-held",false,other,true,true,otherSource);
            Sample("source-neutral",false,other,false,true,otherSource);
            Sample("source-press",true,other,true,true,otherSource);

            frames.Render(false,otherSource,otherTarget);
            RenderTexture.active=otherTarget;
            frames.Render(true,otherSource,otherTarget);
            var moved=frames.CurrentPresentation(otherSource,otherTarget);
            Sample("target-return-held",false,moved,true,true,otherSource,otherTarget);
            Sample("target-neutral",false,moved,false,true,otherSource,otherTarget);
            second.created=false;
            Sample("resource-lost",false,moved,true,true,otherSource,otherTarget);
            second.created=true;
            frames.Render(true,otherSource,otherTarget);
            var recovered=frames.CurrentPresentation(otherSource,otherTarget);
            Sample("resource-return-held",false,recovered,true,true,otherSource,otherTarget);
            Sample("resource-neutral",false,recovered,false,true,otherSource,otherTarget);
            Sample("resource-press",true,recovered,true,true,otherSource,otherTarget);

            // Exercise an input-only route transition without changing the retained trace format.
            CheckInputOnlyTransition(source,otherTarget);
            CheckInputOnlyTransition(otherSource,ordinary);

            var active=frames.CurrentPresentation(otherSource,otherTarget);
            void ActionSample(CooperativeHudAction expected,bool press,bool cancel,bool focused=true) =>
                check(confirm.SampleAction(active,otherSource,otherTarget,focused,press,cancel)==expected,
                    "cooperative action "+expected+" for levels "+press+"/"+cancel+" focus "+focused);

            ActionSample(CooperativeHudAction.None,false,true);
            ActionSample(CooperativeHudAction.None,false,false);
            ActionSample(CooperativeHudAction.Cancel,false,true);
            ActionSample(CooperativeHudAction.None,true,true);
            ActionSample(CooperativeHudAction.None,true,false);
            ActionSample(CooperativeHudAction.None,false,false);
            ActionSample(CooperativeHudAction.None,true,true);
            ActionSample(CooperativeHudAction.None,false,true);
            ActionSample(CooperativeHudAction.None,false,false);
            ActionSample(CooperativeHudAction.Confirm,true,false);
            ActionSample(CooperativeHudAction.None,false,false,false);
            ActionSample(CooperativeHudAction.None,false,true);
            ActionSample(CooperativeHudAction.None,false,false);
            frames.Render(true,otherSource,otherTarget);
            ActionSample(CooperativeHudAction.None,false,true);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            ActionSample(CooperativeHudAction.None,false,true);
            ActionSample(CooperativeHudAction.None,false,false);
            ActionSample(CooperativeHudAction.Cancel,false,true);

            // Retire only the exact receipt removed from composition, even across buffer reuse.
            var hidden=active;
            frames.Render(true,otherSource,otherTarget);
            frames.Render(true,otherSource,otherTarget);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            check(active.Texture==hidden.Texture,"retirement control reuses the backing buffer");
            ActionSample(CooperativeHudAction.None,false,false);
            check(!frames.RetirePresentation(hidden) && !frames.RetirePresentation(null),
                "stale or missing receipts cannot retire the current presentation");
            check(ReferenceEquals(frames.CurrentPresentation(otherSource,otherTarget),active),
                "stale retirement leaves the replacement visible");
            ActionSample(CooperativeHudAction.Confirm,true,false);
            ActionSample(CooperativeHudAction.None,false,false);
            check(frames.RetirePresentation(active) && !frames.RetirePresentation(active) &&
                frames.CurrentPresentation(otherSource,otherTarget)==null,
                "exact retirement hides the frame once");
            ActionSample(CooperativeHudAction.None,false,true);
            draw=() => {throw new InvalidOperationException("controlled hidden draw failure");};
            try {frames.Render(true,otherSource,otherTarget); check(false,"hidden draw must fail");}
            catch (InvalidOperationException error) when (error.Message=="controlled hidden draw failure") {}
            check(frames.CurrentPresentation(otherSource,otherTarget)==null,
                "failed replacement cannot resurrect a withdrawn frame");
            draw=null;
            frames.Render(true,otherSource,otherTarget);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            ActionSample(CooperativeHudAction.None,false,true);
            ActionSample(CooperativeHudAction.None,false,false);
            ActionSample(CooperativeHudAction.Cancel,false,true);

            ActionSample(CooperativeHudAction.None,false,false);
            check(frames.RetirePresentation(active),"composition withdraws after arming");
            frames.Render(true,otherSource,otherTarget);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            ActionSample(CooperativeHudAction.None,true,false);
            ActionSample(CooperativeHudAction.None,false,false);
            ActionSample(CooperativeHudAction.Confirm,true,false);

            var ordered=new CooperativeHudConfirm(frames,true);
            void Ordered(long seq,CooperativeHudAction expected,bool press,bool cancel,bool focused=true,
                         object activeSource=null) =>
                check(ordered.SampleOrderedAction(seq,active,activeSource ?? otherSource,otherTarget,focused,
                    press,cancel)==expected,"ordered HUD action "+seq+" -> "+expected);

            Ordered(0,CooperativeHudAction.None,false,false);
            Ordered(1,CooperativeHudAction.None,true,false);
            Ordered(2,CooperativeHudAction.None,false,false);
            Ordered(2,CooperativeHudAction.None,false,true,false,source);
            check(ReferenceEquals(active,frames.CurrentPresentation(otherSource,otherTarget)),
                "duplicate route and focus notification cannot revoke the active presentation");
            Ordered(3,CooperativeHudAction.Confirm,true,false);
            Ordered(2,CooperativeHudAction.None,false,false);
            Ordered(4,CooperativeHudAction.None,false,true);
            check(!ordered.Sample(active,otherSource,otherTarget,true,false),
                "unsequenced input cannot rearm an ordered feed");
            Ordered(5,CooperativeHudAction.None,false,true);
            Ordered(6,CooperativeHudAction.None,false,false,false,source);
            check(frames.CurrentPresentation(otherSource,otherTarget)==null,
                "new route notification still revokes the active presentation");
            frames.Render(true,otherSource,otherTarget);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            Ordered(5,CooperativeHudAction.None,false,false);
            Ordered(7,CooperativeHudAction.None,false,true);
            Ordered(8,CooperativeHudAction.None,false,false);
            Ordered(9,CooperativeHudAction.Cancel,false,true);

            var release=new CooperativeHudConfirm(frames,orderedInput:true,activateOnRelease:true);
            void Release(long seq,CooperativeHudAction expected,bool press,bool cancel,bool focused=true) =>
                check(release.SampleOrderedAction(seq,active,otherSource,otherTarget,focused,press,cancel)==expected,
                    "release HUD action "+seq+" -> "+expected);

            Release(1,CooperativeHudAction.None,true,false);
            Release(2,CooperativeHudAction.None,false,false);
            Release(3,CooperativeHudAction.None,true,false);
            Release(2,CooperativeHudAction.None,false,false);
            frames.Render(true,otherSource,otherTarget);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            Release(4,CooperativeHudAction.None,true,false);
            Release(5,CooperativeHudAction.Confirm,false,false);
            Release(6,CooperativeHudAction.None,false,false);
            Release(7,CooperativeHudAction.None,false,true);
            Release(8,CooperativeHudAction.None,true,true);
            Release(9,CooperativeHudAction.None,false,true);
            Release(10,CooperativeHudAction.None,false,false);
            Release(11,CooperativeHudAction.None,true,false);
            Release(12,CooperativeHudAction.None,false,true);
            Release(13,CooperativeHudAction.None,false,false);
            Release(14,CooperativeHudAction.None,false,true);
            Release(15,CooperativeHudAction.None,false,false,false);
            Release(16,CooperativeHudAction.None,false,true);
            Release(17,CooperativeHudAction.None,false,false);
            Release(18,CooperativeHudAction.None,false,true);
            check(frames.RetirePresentation(active),"withdraw capture during held cancel");
            frames.Render(true,otherSource,otherTarget);
            active=frames.CurrentPresentation(otherSource,otherTarget);
            Release(19,CooperativeHudAction.None,false,false);
            Release(20,CooperativeHudAction.None,false,true);
            Release(21,CooperativeHudAction.Cancel,false,false);

            Release(23,CooperativeHudAction.None,true,false);
            Release(24,CooperativeHudAction.None,false,false);
            Release(25,CooperativeHudAction.None,true,false);
            Release(27,CooperativeHudAction.None,false,false);
            Release(26,CooperativeHudAction.None,true,true);
            Release(28,CooperativeHudAction.None,false,true);
            Release(30,CooperativeHudAction.None,false,true);
            Release(31,CooperativeHudAction.None,false,false);
            Release(32,CooperativeHudAction.None,false,true);
            Release(33,CooperativeHudAction.Cancel,false,false);

            Ordered(15,CooperativeHudAction.None,false,false);
            Ordered(18,CooperativeHudAction.Confirm,true,false);

            void CheckInputOnlyTransition(object switchedSource,RenderTexture switchedTarget)
            {
                frames.Render(true,otherSource,otherTarget);
                var prior=frames.CurrentPresentation(otherSource,otherTarget);
                check(!confirm.Sample(prior,otherSource,otherTarget,true,false),"original route neutral");
                check(!confirm.Sample(prior,switchedSource,switchedTarget,true,true),"changed route denies held input");
                check(frames.CurrentPresentation(otherSource,otherTarget)==null,"input-only route change revokes old output");
                check(!confirm.Sample(prior,otherSource,otherTarget,true,false),"stale neutral cannot rearm");
                check(!confirm.Sample(prior,otherSource,otherTarget,true,true),"return without redraw cannot confirm");
                frames.Render(true,otherSource,otherTarget);
                var fresh=frames.CurrentPresentation(otherSource,otherTarget);
                check(fresh!=null && !ReferenceEquals(fresh,prior),"return requires a new presentation");
                check(!confirm.Sample(fresh,otherSource,otherTarget,true,true),"new frame rejects held input");
                check(!confirm.Sample(fresh,otherSource,otherTarget,true,false),"fresh neutral rearms");
                check(confirm.Sample(fresh,otherSource,otherTarget,true,true),"fresh press confirms once");
            }
        }
        finally
        {
            RenderTexture.active=previous;
            Camera.current=previousCamera;
        }

        if (evidence==null) return;
        if (Directory.Exists(evidence) || File.Exists(evidence))
            throw new InvalidOperationException("Use a fresh HUD presented-input evidence directory.");
        Directory.CreateDirectory(evidence);
        CooperativeHudFrameChecks.Run(check,Path.Combine(evidence,"recovery"));
        File.WriteAllLines(Path.Combine(evidence,"confirm-trace.txt"),trace);
    }
}
