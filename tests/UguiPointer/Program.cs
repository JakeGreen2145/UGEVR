using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

static class Program
{
    static void Require(bool value) { if (!value) throw new Exception("Pointer invariant failed"); }

    static PanelHitMap Map(double l, double b, double r, double t, int w, int h)
    {
        return new PanelHitMap(new[] { new Position(l,b,1),new Position(l,t,1),
            new Position(r,t,1),new Position(r,b,1) },w,h);
    }

    static void Main()
    {
        var map=Map(-200,-60,800,540,600,420);
        // Check every visible pixel centre against the inverse screen-to-eye transform.
        for (int y=0; y<420; y++) for (int x=0; x<600; x++)
        {
            Require(map.TryMap(x+.5,y+.5,80,60,640,480,out float sx,out float sy));
            Require(Math.Abs((sx-80)*1.5625-200-x-.5)<.001 && Math.Abs((sy-60)*1.25-60-y-.5)<.001);
        }
        foreach (var p in new[] { new Vector2(-1,1),new Vector2(1,-1),new Vector2(600,0),
            new Vector2(0,420),new Vector2(float.NaN,1),new Vector2(1,float.PositiveInfinity) })
            Require(!map.TryMap(p.x,p.y,80,60,640,480,out _,out _));
        var inset=Map(10.1,20.1,48.9,60.9,100,100);
        Require(!inset.TryMap(10.5,30,0,0,10,20,out _,out _));
        Require(inset.TryMap(11,21,0,0,10,20,out _,out _));
        Require(!inset.TryMap(48,21,0,0,10,20,out _,out _));

        var events=EventSystem.current=new EventSystem();
        var caster=new GraphicRaycaster();
        var camera=caster.eventCamera;
        var a=new GameObject("A",caster.Root.transform.gameObject) {Handles=true};
        var leaf=new GameObject("child",a);
        var b=new GameObject("B",caster.Root.transform.gameObject) {Handles=true,AcceptsDrop=true};
        var dropLeaf=new GameObject("drop child",b);
        var trace=new List<string>();
        using var pointer=new SyntheticUguiPointer(events,caster);
        Action onUp=null, onDown=null;
        Action<PointerEventData> onEnter=null;
        var neighbor=new GraphicRaycaster();
        string reparentAt=null;
        ExecuteEvents.Record=(target,data,kind) => {
            Require(data.pointerId==-49001);
            if (kind=="down") Require(data.position==new Vector2(240,180) && data.pointerPressRaycast.module==caster);
            if (kind=="drag") Require(data.pressPosition==new Vector2(240,180) && data.position==new Vector2(560,180));
            if (kind=="scroll") Require(data.scrollDelta==new Vector2(1,-2));
            if (kind=="drop") Require(target==b && data.pointerDrag==a && data.dragging &&
                !data.eligibleForClick && data.pointerCurrentRaycast.gameObject==dropLeaf && data.pointerPressRaycast.gameObject==leaf);
            trace.Add(target.Name+kind);
            if (kind=="enter") onEnter?.Invoke(data);
            if (kind==reparentAt) a.transform.parent=neighbor.Root.transform;
            if (kind=="up") onUp?.Invoke();
            if (kind=="down") onDown?.Invoke();
        };
        void Sample(bool pressed,bool moved=false,bool scroll=false)
        {
            caster.Leaf=moved ? b : leaf;
            pointer.Sample(caster,map,new Vector2(moved?550:50,90),true,true,pressed,scroll?new Vector2(1,-2):default);
        }
        void Check(string expected)
        {
            string actual=String.Join(" ",trace);
            if (actual!=expected) throw new Exception(actual+" != "+expected);
            trace.Clear();
        }
        Sample(true); Sample(false); Sample(true); Sample(false); pointer.Cancel();
        Check("Aenter Adown Ainit Aup Aclick Aexit");
        Sample(false); Sample(true); Sample(true,true); Sample(true,true,true); Sample(false,true); pointer.Cancel();
        Check("Aenter Adown Ainit Aexit Benter Abegin Adrag Bscroll Aup Aend Bexit");
        foreach (string loss in new[]{"track","focus","system","camera","viewport","target","map"})
        {
            Sample(false); Sample(true); Sample(true,true);
            if (loss=="system") EventSystem.current=new EventSystem();
            if (loss=="camera") caster.Root.worldCamera=new Camera();
            var viewport=camera.pixelRect;
            if (loss=="viewport") camera.pixelRect=default;
            pointer.Sample(loss=="target"?new GraphicRaycaster():caster,loss=="map"?null:map,
                new Vector2(550,90),loss!="track",loss!="focus",false,default);
            EventSystem.current=events; caster.Root.worldCamera=camera; camera.pixelRect=viewport;
            Sample(true); Sample(false); pointer.Cancel();
            Check("Aenter Adown Ainit Aexit Benter Abegin Adrag Aup Aend Bexit Aenter Aexit");
        }
        foreach (string phase in new[]{"down","init","after-press","begin","drag","after-drag"})
        {
            reparentAt=phase;
            Sample(false); Sample(true);
            if (phase=="after-press") a.transform.parent=neighbor.Root.transform;
            if (phase!="down" && phase!="init") Sample(true,true,phase!="after-drag");
            if (phase=="after-drag")
            {
                a.transform.parent=neighbor.Root.transform;
                Sample(true,false,true);
            }
            Check(phase switch {
                "down" => "Aenter Adown Aup Aexit",
                "init" or "after-press" => "Aenter Adown Ainit Aup Aexit",
                "begin" => "Aenter Adown Ainit Aexit Benter Abegin Aup Aend Bexit",
                _ => "Aenter Adown Ainit Aexit Benter Abegin Adrag Aup Aend Bexit"
            });
            reparentAt=null;
            a.transform.parent=caster.Root.transform;
            Sample(true); Sample(false);
            Check("Aenter");
            Sample(true); Sample(false); pointer.Cancel();
            Check("Adown Ainit Aup Aclick Aexit");
        }
        foreach (bool dragging in new[]{false,true})
        foreach (bool revoked in new[]{false,true})
        {
            var firstOwner=new object();
            var nextOwner=new object();
            void CapturedSample(object owner,bool pressed,bool moved=false,bool scroll=false,PanelHitMap replacementMap=null)
            {
                caster.Leaf=moved ? b : leaf;
                pointer.Sample(caster,owner,replacementMap ?? map,new Vector2(moved?550:50,90),
                    true,true,pressed,scroll?new Vector2(1,-2):default);
            }
            CapturedSample(firstOwner,false);
            CapturedSample(firstOwner,true);
            if (dragging) CapturedSample(firstOwner,true,true,replacementMap:Map(-200,-60,800,540,600,420));
            Check(dragging ? "Aenter Adown Ainit Aexit Benter Abegin Adrag" : "Aenter Adown Ainit");

            CapturedSample(revoked ? null : nextOwner,!revoked,dragging,true);
            Check(dragging ? "Aup Aend Bexit" : "Aup Aexit");
            onEnter=data => Require(data.delta.sqrMagnitude==0 && !data.eligibleForClick && !data.dragging);
            CapturedSample(nextOwner,true,true,true);
            onEnter=null;
            CapturedSample(nextOwner,true,false,true);
            Check("Benter Bexit Aenter");
            CapturedSample(nextOwner,false);
            Check("");
            CapturedSample(nextOwner,true);
            CapturedSample(nextOwner,false);
            pointer.Cancel();
            Check("Adown Ainit Aup Aclick Aexit");
        }
        foreach (Action interrupt in new Action[]{ ()=>caster.Leaf=b, pointer.Cancel })
        {
            onUp=interrupt;
            Sample(false); Sample(true); Sample(false); pointer.Cancel();
            Check("Aenter Adown Ainit Aup Aexit");
        }
        onUp=null;
        using var dropPointer=new SyntheticUguiPointer(events,caster,allowDrop:true);
        void DropSample(bool pressed,bool moved)
        {
            caster.Leaf=moved ? dropLeaf : leaf;
            dropPointer.Sample(caster,map,new Vector2(moved?550:50,90),true,true,pressed,default);
        }
        foreach (string outcome in new[]{"drop","cancel","replacement","foreign","disabled","different-hit"})
        {
            DropSample(false,false); DropSample(true,false); DropSample(true,true);
            Check("Aenter Adown Ainit Aexit Benter Abegin Adrag");
            onUp=outcome switch {
                "replacement" => dropPointer.Cancel,
                "foreign" => () => b.transform.parent=neighbor.Root.transform,
                "disabled" => () => b.AcceptsDrop=false,
                "different-hit" => () => caster.Leaf=leaf,
                _ => null
            };
            if (outcome=="cancel") dropPointer.Cancel();
            else DropSample(false,true);
            onUp=null;
            dropPointer.Cancel();
            Check(outcome=="drop" ? "Aup Bdrop Aend Bexit" : "Aup Aend Bexit");
            b.transform.parent=caster.Root.transform;
            b.AcceptsDrop=true;
        }
        DropSample(false,false); DropSample(true,false); DropSample(false,true); dropPointer.Cancel();
        Check("Aenter Adown Ainit Aexit Benter Aup Bexit");
        using var ordered=new SyntheticUguiPointer(events,caster,allowDrop:true,orderedInput:true);
        var orderedOwner=new object();
        void Feed(long seq,bool pressed,bool moved=false,bool scroll=false,bool focused=true)
        {
            caster.Leaf=moved?dropLeaf:leaf;
            ordered.SampleOrdered(seq,caster,orderedOwner,map,new Vector2(moved?550:50,90),
                true,focused,pressed,scroll?new Vector2(1,-2):default);
        }
        Feed(1,false); Feed(2,true); Feed(1,false,focused:false);
        Feed(4,false,scroll:true); // Drop the gap sample, including release and scroll.
        Check("Aenter Adown Ainit Aup Aexit");
        Feed(3,false); Feed(5,true); Feed(6,false);
        Check("Aenter");
        Feed(7,true); Feed(8,true,true);
        Check("Adown Ainit Aexit Benter Abegin Adrag");
        Feed(10,false,true,true);
        Check("Aup Aend Bexit");
        ordered.Sample(caster,orderedOwner,map,new Vector2(50,90),true,true,false,default);
        Feed(11,true); Feed(12,false);
        Check("Aenter");
        Feed(13,true); Feed(14,false); ordered.Dispose();
        Check("Adown Ainit Aup Aclick Aexit");
        var foreignHover=new GameObject("foreign",neighbor.Root.transform.gameObject) {Handles=true};
        PointerEventData hoverData=null;
        onEnter=data => {
            hoverData=data;
            Require(data.pointerEnter==leaf && data.hovered.Contains(a));
            data.hovered.Clear();
            data.hovered.Add(foreignHover);
            data.pointerEnter=foreignHover;
        };
        Sample(false);
        Check("Aenter");
        Require(hoverData.pointerEnter==leaf && hoverData.hovered.Contains(a) && !hoverData.hovered.Contains(foreignHover));
        onEnter=data => {
            Require(data.pointerEnter==b && data.hovered.Contains(b) && !data.hovered.Contains(foreignHover));
            data.hovered=null;
        };
        Sample(false,true); pointer.Cancel();
        Check("Aexit Benter Bexit");
        onEnter=data => hoverData=data;
        onUp=() => {
            hoverData.hovered=new List<GameObject>{foreignHover};
            hoverData.pointerEnter=foreignHover;
        };
        Sample(false); Sample(true); pointer.Cancel();
        Check("Aenter Adown Ainit Aup Aexit");
        Require(hoverData.hovered.Count==0 && hoverData.pointerEnter==null);
        onUp=null; onEnter=null;
        onEnter=data => data.scrollDelta=new Vector2(93,-7);
        Sample(false,scroll:true);
        Check("Aenter Ascroll");
        pointer.Cancel();
        Check("Aexit");

        foreach (Action<PointerEventData> mutate in new Action<PointerEventData>[] {
            _ => caster.Leaf=b,
            data => data.position=new Vector2(560,180),
            data => data.pointerCurrentRaycast=default
        })
        {
            onEnter=mutate;
            Sample(false,scroll:true);
            Check("Aenter");
            onEnter=null;
            Sample(false,moved:true,scroll:true);
            pointer.Cancel();
            Check("Aexit Benter Bscroll Bexit");
        }

        Sample(false); Sample(true);
        onUp=() => caster.Leaf=b;
        Sample(false,scroll:true);
        onUp=null;
        pointer.Cancel();
        Check("Aenter Adown Ainit Aup Aexit");
        // Same raycast leaf, same canvas, different ancestor scroll handler.
        onEnter=_ => leaf.transform.parent=b.transform;
        Sample(false,scroll:true);
        Check("Aenter");
        onEnter=null;
        Sample(false,scroll:true);
        pointer.Cancel();
        Check("Aexit Benter Bscroll Bexit");
        leaf.transform.parent=a.transform;

        Sample(false); Sample(true);
        onUp=() => leaf.transform.parent=b.transform;
        Sample(false,scroll:true);
        onUp=null;
        pointer.Cancel();
        Check("Aenter Adown Ainit Aup Aexit");
        leaf.transform.parent=a.transform;

        Sample(false,moved:true);
        onEnter=_ => leaf.transform.parent=b.transform;
        Sample(true);
        onEnter=null;
        Check("Benter Bexit Aenter Aexit");
        leaf.transform.parent=a.transform;
        Sample(true); Sample(false);
        Check("Aenter");
        Sample(true); Sample(false); pointer.Cancel();
        Check("Adown Ainit Aup Aclick Aexit");

        onDown=() => leaf.transform.parent=b.transform;
        Sample(false); Sample(true);
        onDown=null;
        Check("Aenter Adown Aup Aexit");
        leaf.transform.parent=a.transform;
        Sample(false); Sample(true); Sample(false); pointer.Cancel();
        Check("Aenter Adown Ainit Aup Aclick Aexit");
        // The leaf and handlers remain owned, but down changed which UI is hit.
        onDown=() => caster.Leaf=b;
        Sample(false); Sample(true);
        onDown=null;
        Check("Aenter Adown Aup Aexit");
        Sample(true); Sample(false);
        Check("Aenter");
        Sample(true); Sample(false); pointer.Cancel();
        Check("Adown Ainit Aup Aclick Aexit");
        Console.WriteLine("PASS 252000 pixel centres, ordered input, hover ownership, live press hit, click, owned drop, scroll, loss, reparenting and neutral rearm");
        NavigationChecks.Run();
        TextChecks.Run();
        CylindricalChecks.Run();
    }
}
