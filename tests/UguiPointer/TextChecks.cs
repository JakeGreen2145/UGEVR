using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

static class TextChecks
{
    public static void Run()
    {
        var events=EventSystem.current=new EventSystem();
        var canvas=new Canvas();
        var other=new Canvas();
        var field=new InputField(new GameObject("text",canvas.transform.gameObject));
        var foreign=new InputField(new GameObject("foreign",other.transform.gameObject));
        var owner=new object();
        var trace=new List<string>();
        field.changed=value => {
            if (field.isFocused || events.currentSelectedGameObject!=null)
                throw new Exception("Synthetic text took native focus");
            trace.Add(value);
        };
        using var entry=new SyntheticUguiText(events,canvas,field);
        void Sample(string text=null,bool backspace=false,bool tracked=true,bool focused=true,InputField selected=null) =>
            entry.Sample(selected ?? field,owner,tracked,focused,text,backspace);
        void Check(string value,params string[] changes)
        {
            if (field.text!=value || foreign.text!="" || string.Join("|",trace)!=string.Join("|",changes) ||
                trace.Count!=changes.Length)
                throw new Exception("Unexpected synthetic text edits");
            trace.Clear();
        }
        var scalar=char.ConvertFromUtf32(0x1F642);
        Sample("ignored");
        Sample(); Sample("a"); Sample("a");
        Sample(); Sample(scalar); Sample(); Sample(backspace:true);
        Check("a","a","a"+scalar,"a");

        foreach (char refused in new[]{(char)10,(char)0x2028,(char)0xD800,(char)0xDC00,(char)0})
        { Sample(); Sample(refused.ToString()); }
        field.characterLimit=2;
        Sample(); Sample(scalar); Sample("ignored");
        Sample(); Sample("z",backspace:true);
        Check("a");
        Sample(); Sample("b"); Sample(); Sample(backspace:true);
        Check("a","ab","a");

        foreach (string loss in new[]{"track","focus","native-focus","selection","target","reparent","disabled","readonly","password","validator","multiline","owner"})
        {
            Sample();
            if (loss=="native-focus") field.isFocused=true;
            if (loss=="selection") events.currentSelectedGameObject=foreign.gameObject;
            if (loss=="reparent") field.gameObject.transform.parent=other.transform;
            if (loss=="disabled") field.interactable=false;
            if (loss=="readonly") field.readOnly=true;
            if (loss=="password") field.inputType=InputField.InputType.Password;
            if (loss=="validator") field.onValidateInput=(_,__,c) => c;
            if (loss=="multiline") field.lineType=InputField.LineType.MultiLineNewline;
            if (loss=="owner") entry.Sample(field,new object(),true,true,"b",false);
            else Sample("b",tracked:loss!="track",focused:loss!="focus",selected:loss=="target"?foreign:field);
            if (loss=="selection" && events.currentSelectedGameObject!=foreign.gameObject)
                throw new Exception("Existing selection lost");
            field.isFocused=false;
            events.currentSelectedGameObject=null;
            field.gameObject.transform.parent=canvas.transform;
            field.interactable=true;
            field.readOnly=false;
            field.inputType=InputField.InputType.Standard;
            field.onValidateInput=null;
            field.lineType=InputField.LineType.SingleLine;
            Sample("b"); Sample(backspace:true);
            Check("a");
        }
        Sample(); entry.Cancel(); Sample(backspace:true);
        Check("a");
        field.changed=value => { trace.Add(value); entry.Cancel(); };
        Sample(); Sample("b"); Sample(backspace:true);
        Check("ab","ab");
        entry.Dispose();
        try { Sample(backspace:true); throw new Exception("Disposed channel accepted an input sample"); }
        catch (ObjectDisposedException) { }
        Check("ab");
        field.characterLimit=0;
        field.changed=value => trace.Add(value);
        using var ordered=new SyntheticUguiText(events,canvas,field,orderedInput:true);
        var nextOwner=new object();
        void Feed(long seq,string text=null,bool backspace=false,bool focused=true,object capture=null,
                  InputField selected=null) =>
            ordered.SampleOrdered(seq,selected ?? field,capture ?? owner,true,focused,text,backspace);
        Feed(0); Feed(1,"ignored");
        Check("ab");
        Feed(2); Feed(2,focused:false,capture:nextOwner,selected:foreign);
        Feed(3,scalar); Feed(3,scalar);
        Check("ab"+scalar,"ab"+scalar);
        Feed(4); Feed(6,backspace:true); Feed(5); Feed(7,"ignored");
        Check("ab"+scalar);
        Feed(9); Feed(10,backspace:true);
        Check("ab","ab");
        Feed(11); Feed(12,focused:false);
        Feed(11); ordered.Sample(field,owner,true,true,null,false);
        Feed(13,"ignored");
        Check("ab");
        Feed(14); Feed(15,capture:nextOwner); Feed(16,"ignored",capture:nextOwner);
        Feed(17,capture:nextOwner); Feed(18,"x",capture:nextOwner);
        Check("abx","abx");
        Feed(19,capture:nextOwner); ordered.Cancel(); Feed(19,capture:nextOwner);
        Feed(20,backspace:true,capture:nextOwner);
        Check("abx");
        Feed(21,capture:nextOwner); Feed(22,backspace:true,capture:nextOwner);
        Check("ab","ab");
        ordered.Dispose();
        using var replace=new SyntheticUguiText(events,canvas,field,orderedInput:true);
        void Neutral(long seq,object capture=null) => replace.SampleOrdered(seq,field,capture ?? owner,true,true,null,false);
        void Replace(long? seq,string expected,string value,bool focused=true,object capture=null) =>
            replace.SampleReplacement(field,capture ?? owner,true,focused,expected,value,seq);

        Neutral(1); Replace(2,"old","ignored"); Replace(3,"ab","ignored");
        Check("ab");
        Neutral(4); Replace(null,"ab","ignored"); Replace(5,"ab",scalar);
        Check(scalar,scalar);
        Neutral(6); Replace(5,scalar,"ignored"); Replace(7,scalar,scalar);
        Check(scalar);
        Neutral(8); field.characterLimit=1; Replace(9,scalar,scalar+"x");
        Check(scalar);
        Neutral(10); Replace(11,scalar,"");
        Check("","");
        Neutral(12); Replace(13,"","\n"); Replace(14,"","ignored");
        Check("");
        Neutral(15); Replace(17,"","x"); Replace(18,"","x");
        Check("");
        Neutral(19); Replace(20,"","x",capture:nextOwner);
        Replace(21,"","x",capture:nextOwner); Neutral(22,nextOwner);
        Replace(23,"","x",capture:nextOwner);
        Check("x","x");
        Neutral(24,nextOwner); Replace(25,"x","",focused:false,capture:nextOwner);
        Replace(26,"x","",capture:nextOwner);
        Check("x");
        Neutral(27,nextOwner); Replace(28,"x","",capture:nextOwner);
        Check("","");
        Console.WriteLine("PASS owned uGUI text, exact replacement, ordered text gaps, scalar backspace, neutral rearm, focus loss and teardown");
    }
}
