using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

static class NavigationChecks
{
    public static void Run()
    {
        var events=EventSystem.current=new EventSystem();
        var canvas=new Canvas();
        var other=new Canvas();
        var a=new Selectable(new GameObject("A",canvas.transform.gameObject){Handles=true});
        var b=new Selectable(new GameObject("B",canvas.transform.gameObject){Handles=true});
        var foreign=new Selectable(new GameObject("X",other.transform.gameObject){Handles=true});
        var links=new Navigation {mode=Navigation.Mode.Explicit,selectOnRight=b,selectOnUp=foreign};
        a.navigation=links;
        b.navigation=new Navigation {mode=Navigation.Mode.Explicit,selectOnLeft=a};
        var trace=new List<string>();
        Action<GameObject,string> callback=null;
        ExecuteEvents.RecordNavigation=(target,kind) => {
            trace.Add(target.Name+":"+kind);
            callback?.Invoke(target,kind);
        };
        using var nav=new SyntheticUguiNavigation(events,canvas,a);
        void Sample(MoveDirection direction=MoveDirection.None,bool submit=false,bool cancel=false,
            bool tracked=true,bool focused=true,Canvas selected=null) =>
            nav.Sample(selected ?? canvas,tracked,focused,direction,submit,cancel);
        void Check(GameObject expectedSelection,string expected)
        {
            string actual=String.Join(" ",trace);
            if (actual!=expected || events.currentSelectedGameObject!=expectedSelection)
                throw new Exception("Navigation: "+actual+" != "+expected);
            trace.Clear();
        }

        events.SetSelectedGameObject(foreign.gameObject);
        Sample(); Sample(submit:true); nav.Cancel();
        Check(foreign.gameObject,"X:select");
        events.SetSelectedGameObject(null);
        Sample(MoveDirection.Right);
        Check(null,"X:deselect");
        Sample(); Sample(MoveDirection.Up);
        Check(a.gameObject,"A:select");
        Sample(); Sample(MoveDirection.Right); Sample(MoveDirection.Left); Sample(submit:true);
        Check(b.gameObject,"A:deselect B:select");
        Sample(); Sample(submit:true); Sample(submit:true);
        Check(b.gameObject,"B:submit");
        Sample(); Sample(submit:true,cancel:true); Sample(cancel:true);
        Check(b.gameObject,"");
        Sample(); Sample(cancel:true); Sample(cancel:true);
        Check(null,"B:cancel B:deselect");

        a.navigation=new Navigation {mode=Navigation.Mode.Explicit,selectOnDown=b};
        b.navigation=new Navigation {mode=Navigation.Mode.Explicit,selectOnUp=a};
        Sample(); Sample(MoveDirection.Down); Sample(); Sample(MoveDirection.Up); nav.Cancel();
        Check(null,"A:select A:deselect B:select B:deselect A:select A:deselect");
        a.navigation=new Navigation {mode=Navigation.Mode.Automatic,selectOnRight=b};
        Sample(); Sample(MoveDirection.Right); nav.Cancel();
        Check(null,"A:select A:deselect");
        a.navigation=links;

        foreach (string loss in new[]{"tracking","focus","canvas","interactable","reparent"})
        {
            Sample(); Sample(MoveDirection.Right);
            Check(b.gameObject,"A:select A:deselect B:select");
            if (loss=="interactable") b.interactable=false;
            if (loss=="reparent") b.gameObject.transform.parent=other.transform;
            Sample(submit:true,tracked:loss!="tracking",focused:loss!="focus",selected:loss=="canvas"?other:canvas);
            b.interactable=true;
            b.gameObject.transform.parent=canvas.transform;
            Sample(submit:true); Sample(submit:true);
            Check(null,"B:deselect");
            Sample(); Sample(submit:true); nav.Cancel();
            Check(null,"A:select A:submit A:deselect");
        }

        Sample();
        callback=(target,kind) => { if (kind=="deselect") a.navigation=default; };
        Sample(MoveDirection.Right);
        Check(null,"A:select A:deselect");
        callback=null;
        a.navigation=links;
        Sample();
        callback=(target,kind) => { if (kind=="select" && target==b.gameObject) nav.Cancel(); };
        Sample(MoveDirection.Right);
        Check(null,"A:select A:deselect B:select B:deselect");
        callback=null;
        Sample();
        callback=(target,kind) => { if (kind=="submit") events.SetSelectedGameObject(foreign.gameObject); };
        Sample(submit:true); nav.Cancel();
        Check(foreign.gameObject,"A:select A:submit A:deselect X:select");
        callback=null;
        events.SetSelectedGameObject(null);
        Sample(); nav.Dispose();
        Check(null,"X:deselect A:select A:deselect");
        using var release=new SyntheticUguiNavigation(events,canvas,a,submitOnRelease:true);
        void Hold(bool submit=false, bool cancel=false, MoveDirection direction=MoveDirection.None, bool focused=true) =>
            release.Sample(canvas,true,focused,direction,submit,cancel);

        Hold(submit:true); Hold(); Hold(submit:true); Hold(submit:true);
        Check(a.gameObject,"A:select");
        Hold(); Hold();
        Check(a.gameObject,"A:submit");
        Hold(submit:true); Hold(submit:true,direction:MoveDirection.Right); Hold(submit:true); Hold();
        Hold(submit:true); Hold(cancel:true); Hold();
        Check(a.gameObject,"");
        Hold(submit:true); Hold(submit:true,focused:false); Hold(submit:true); Hold();
        Check(a.gameObject,"A:deselect A:select");

        Hold(submit:true);
        callback=(target,kind) => { if (kind=="submit") events.SetSelectedGameObject(foreign.gameObject); };
        Hold(); Hold(); release.Cancel();
        Check(foreign.gameObject,"A:submit A:deselect X:select");
        callback=null;
        events.SetSelectedGameObject(null);
        Hold(); Hold(submit:true); release.Dispose();
        Check(null,"X:deselect A:select A:deselect");
        b.navigation=new Navigation {mode=Navigation.Mode.Explicit,selectOnLeft=a};
        using var ordered=new SyntheticUguiNavigation(events,canvas,a,submitOnRelease:true,orderedInput:true);
        void Feed(long seq, MoveDirection direction=MoveDirection.None, bool submit=false,
                  bool focused=true, Canvas selected=null) =>
            ordered.SampleOrdered(seq,selected ?? canvas,true,focused,direction,submit,false);

        Feed(0);
        ordered.Sample(canvas,true,true,MoveDirection.None,false,false);
        Check(null,"");
        Feed(1); Feed(2,MoveDirection.Right);
        Feed(1,focused:false,selected:other);
        Check(b.gameObject,"A:select A:deselect B:select");
        Feed(3); Feed(4,submit:true);
        Feed(6); // Missing sample may have canceled this press.
        Feed(5,focused:false,selected:other);
        Check(b.gameObject,"");
        Feed(7,submit:true);
        Feed(8); // A new uninterrupted press and release.
        Check(b.gameObject,"B:submit");
        Feed(10,MoveDirection.Left); Feed(11,MoveDirection.Left);
        ordered.Sample(canvas,true,true,MoveDirection.None,false,false);
        Feed(12,MoveDirection.Left);
        Check(b.gameObject,"");
        Feed(13); Feed(14,MoveDirection.Left);
        Feed(15,focused:false,selected:other);
        Check(null,"B:deselect A:select A:deselect");
        Feed(14);
        Feed(16,submit:true);
        Check(null,"");
        Feed(17); Feed(18,submit:true); Feed(19);
        ordered.Dispose();
        Check(null,"A:select A:submit A:deselect");
        Console.WriteLine("PASS explicit uGUI navigation, ordered input, release submit, focus and ownership loss, neutral rearm and foreign selection protection");
    }
}
