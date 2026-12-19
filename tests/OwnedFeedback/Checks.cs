using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Ugevr;
using Hub=UnityEngine.InputSystem.InputSystem;

class Checks : IOwnedFeedbackOutput
{
    readonly List<string> events=new();
    bool fail;
    public bool Pulse(FeedbackHand hand,float intensity,int frequencyHz,int milliseconds)
    {
        events.Add(FormattableString.Invariant($"{hand} {intensity} {frequencyHz} {milliseconds}"));
        return !fail || hand!=FeedbackHand.Left;
    }
    public bool Stop(FeedbackHand hand)
    {
        events.Add("stop "+hand);
        if(fail && hand==FeedbackHand.Left) throw new Exception();
        return true;
    }
    void Expect(params string[] expected)
    {
        Check(String.Join(",",events)==String.Join(",",expected),"Unexpected output "+String.Join(",",events));
        events.Clear();
    }
    static void Check(bool ok,string message) {if(!ok) throw new Exception(message);}
    static void Main()
    {
        foreach(string loss in new[]{"focus","menu","disable","session","source","slot","id","current","disabled","layout","remove","external","dispose","replace"})
            new Checks().Run(loss);
        Console.WriteLine("Owned gamepad feedback checks passed");
    }
    unsafe void Run(string loss)
    {
        Hub.Reset();
        var other=new Gamepad {added=true,enabled=true};
        Hub.Devices.Add(other);
        other.MakeCurrent();
        var owner=new PublicOwnedGamepad(typeof(Hub).Assembly,false,"Test",OwnedGamepadButton.West,true);
        owner.Add(true);
        var pad=Gamepad.current;
        var context=new GamepadFeedbackContext {Enabled=true,Focused=true,DeviceId=38,Source=1,Session=2};
        Check(owner.ObserveFeedback(context,this).Reason=="wrong_slot" && Hub.Listeners==0,"wrong slot");
        context.DeviceId=owner.FeedbackDeviceId;
        var trace=owner.ObserveFeedback(context,null);
        Hub.Send(pad,1,1);
        Check(trace.Accepted==1 && trace.OutputStatus=="unavailable","software only "+trace.Reason);
        var source=owner.ObserveFeedback(context,this);
        Check(!trace.Active && Hub.Listeners==1,"single subscription");
        InputDeviceCommandDelegate downstream=(d,c)=>91;
        Hub.onDeviceCommand+=downstream;
        Check(Hub.Send(other,1,1)==91 && Hub.Send(pad,1,1,16,"ABCD")==91,"pass through");
        Check(source.Accepted==0 && source.IgnoredDevices==1,"ignore even same id");
        Expect();
        Check(Hub.Send(pad,.25f,-2)==91,"owned pass through");
        Expect("Left 0.25 80 100");
        Hub.Send(pad,0,2);
        Expect("stop Left","Right 1 160 100");
        Hub.Send(pad,1,1,8);
        Expect("stop Right");
        Hub.Send(pad,float.NaN,1);
        Hub.Send(pad,1,float.PositiveInfinity);
        Hub.Send(pad,1,1,20);
        Check(source.Accepted==2 && source.Conversion=="unsupported","malformed");
        Expect();
        fail=true;
        Hub.Send(pad,1,.5f);
        Expect("Left 1 80 100","stop Left","Right 0.5 160 100");
        Check(source.StopFailed && source.OutputStatus=="unavailable","independent failures");
        fail=false;
        Hub.Send(pad,0,0);
        Expect("stop Right");
        Hub.Send(pad,1,1);
        Expect("Left 1 80 100","Right 1 160 100");
        fail=loss=="dispose";
        switch(loss)
        {
            case "focus": context.Focused=false;break;
            case "menu": context.InMenu=true;break;
            case "disable": context.Enabled=false;break;
            case "session": ++context.Session;break;
            case "source": ++context.Source;break;
            case "slot": ++context.DeviceId;break;
            case "id": ++pad.deviceId;Hub.Send(pad,1,1);break;
            case "current": other.MakeCurrent();break;
            case "disabled": pad.enabled=false;break;
            case "layout": Hub.Replace(pad.layout);break;
            case "remove": owner.Remove();break;
            case "external": Hub.RemoveDevice(pad);break;
            case "dispose": source.Dispose();break;
            case "replace": owner.ObserveFeedback(context,this).Dispose();break;
        }
        if(loss=="external" || loss=="layout" || loss=="remove") Check(!source.Active,"immediate "+loss);
        source.Tick(context);
        Check(!source.Active && Hub.Listeners==1 && !source.DetachFailed,loss);
        Expect("stop Left","stop Right");
        source.Dispose();
        Check(Hub.Send(pad,1,1)==91 && other.added && other.enabled,"unrelated listener and device");
        Expect();
        Hub.onDeviceCommand-=downstream;
        if(owner.NeedsCleanup) owner.Remove();
    }
}
