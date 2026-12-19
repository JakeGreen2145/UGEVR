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
        Console.WriteLine("PASS owned uGUI text, scalar backspace, invalid edits, neutral rearm, focus loss and teardown");
    }
}
