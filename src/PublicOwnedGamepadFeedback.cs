using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Ugevr
{
    public enum FeedbackHand { Left, Right }

    // A session-local output. Replace the previous pulse for this hand, expire
    // autonomously at the deadline, and never reset another producer's output.
    public interface IOwnedFeedbackOutput
    {
        bool Pulse(FeedbackHand hand,float intensity,int frequencyHz,int milliseconds);
        bool Stop(FeedbackHand hand);
    }

    public struct GamepadFeedbackContext
    {
        // Route selection uses Unity deviceId, never Gamepad.all order or an XInput index.
        public int DeviceId;
        public ulong Session,Source;
        public bool Enabled,Focused,InMenu;
    }

    public sealed partial class PublicOwnedGamepad
    {
        Feedback feedback;
        PropertyInfo deviceIdProperty;
        Func<object,int> getDeviceId;
        Func<object,string> getSerial;
        partial void EndFeedback()
        {
            if(feedback!=null) feedback.Close("ownership_lost");
        }

        static Func<object,int> BindIntProperty(PropertyInfo prop)
        {
            try
            {
                var getter=prop.GetGetMethod(false);
                if(getter!=null && !getter.IsStatic)
                {
                    var dm=new DynamicMethod("UgevrGetInt_"+prop.Name,typeof(int),new[]{typeof(object)},typeof(PublicOwnedGamepad),true);
                    var il=dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass,getter.DeclaringType);
                    il.Emit(getter.IsVirtual?OpCodes.Callvirt:OpCodes.Call,getter);
                    il.Emit(OpCodes.Ret);
                    return (Func<object,int>)dm.CreateDelegate(typeof(Func<object,int>));
                }
            }
            catch {}
            return target=>(int)prop.GetValue(target,null);
        }

        static Func<object,string> BindDescriptionSerial(PropertyInfo descriptionProp,PropertyInfo serialProp)
        {
            try
            {
                var descGetter=descriptionProp.GetGetMethod(false);
                var serialGetter=serialProp.GetGetMethod(false);
                if(descGetter!=null && !descGetter.IsStatic && serialGetter!=null && !serialGetter.IsStatic)
                {
                    var descType=descGetter.ReturnType;
                    var dm=new DynamicMethod("UgevrGetDeviceSerial",typeof(string),new[]{typeof(object)},typeof(PublicOwnedGamepad),true);
                    var il=dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass,descGetter.DeclaringType);
                    il.Emit(descGetter.IsVirtual?OpCodes.Callvirt:OpCodes.Call,descGetter);
                    if(descType.IsValueType)
                    {
                        var local=il.DeclareLocal(descType);
                        il.Emit(OpCodes.Stloc,local);
                        il.Emit(OpCodes.Ldloca,local);
                        il.Emit(OpCodes.Call,serialGetter);
                    }
                    else
                    {
                        il.Emit(serialGetter.IsVirtual?OpCodes.Callvirt:OpCodes.Call,serialGetter);
                    }
                    il.Emit(OpCodes.Ret);
                    return (Func<object,string>)dm.CreateDelegate(typeof(Func<object,string>));
                }
            }
            catch {}
            return target=>(string)serialProp.GetValue(descriptionProp.GetValue(target,null),null);
        }

        public int FeedbackDeviceId
        {
            get
            {
                try
                {
                    if(!HasOwnedDevice || AddFailures!=0 || CleanupStatus!="owned_device_added" ||
                       currentConflict || layoutConflict || !Added(owned) || !Object.ReferenceEquals(Current(),owned) ||
                       !getEnabled(owned) || getLayout(owned)!=layoutName) return 0;
                    var readSerial = getSerial ?? (getSerial = BindDescriptionSerial(description,serial));
                    if(readSerial(owned)!=identity) return 0;
                    CheckGameplayDevices();
                    var readId = getDeviceId;
                    if(readId==null)
                    {
                        var prop = deviceIdProperty ?? (deviceIdProperty = Property(padType,"deviceId",false,typeof(int)));
                        readId = getDeviceId = BindIntProperty(prop);
                    }
                    return readId(owned);
                }
                catch {return 0;}
            }
        }

        // Explicit opt-in after Add. Drive Tick on the binding thread on every
        // context change. Loss is terminal, so resume needs a fresh selection.
        public Feedback ObserveFeedback(GamepadFeedbackContext context,IOwnedFeedbackOutput output)
        {
            if(feedback!=null) feedback.Close("source_changed");
            var next=new Feedback(this,context,output);
            feedback=next;
            next.Start();
            return next;
        }

        public sealed class Feedback : IDisposable
        {
            readonly PublicOwnedGamepad owner;
            readonly GamepadFeedbackContext selected;
            readonly IOwnedFeedbackOutput output;
            readonly float[] speedsBuffer=new float[2];
            EventInfo commands;
            Delegate handler;
            bool left,right;
            public bool Active {get;private set;}
            public string Reason {get;private set;}
            public string Conversion {get;private set;}
            public string OutputStatus {get;private set;}
            public bool StopFailed {get;private set;}
            public bool DetachFailed {get;private set;}
            public int Accepted {get;private set;}
            public int IgnoredDevices {get;private set;}

            internal Feedback(PublicOwnedGamepad owner,GamepadFeedbackContext selected,IOwnedFeedbackOutput output)
            {
                this.owner=owner;
                this.selected=selected;
                this.output=output;
                OutputStatus=output==null?"unavailable":"idle";
                Conversion="none";
            }

            internal void Start()
            {
                Active=true;
                Tick(selected);
                if(!Active) return;
                try
                {
                    Assembly assembly=owner.padType.Assembly;
                    const string ns="UnityEngine.InputSystem.";
                    Type header=assembly.GetType(ns+"LowLevel.InputDeviceCommand",true);
                    Type device=assembly.GetType(ns+"InputDevice",true);
                    Type code=assembly.GetType(ns+"Utilities.FourCC",true);
                    commands=assembly.GetType(ns+"InputSystem",true).GetEvent("onDeviceCommand",BindingFlags.Public|BindingFlags.Static);
                    Type callback=commands.EventHandlerType;
                    MethodInfo invoke=callback.GetMethod("Invoke");
                    var args=invoke.GetParameters();
                    Field(header,"type",code,0);
                    Field(header,"sizeInBytes",typeof(int),0);
                    if(!header.IsPublic || !header.IsExplicitLayout || Marshal.SizeOf(header)!=8 ||
                       Marshal.SizeOf(code)!=4 ||
                       Marshal.OffsetOf(header,"type").ToInt32()!=0 || Marshal.OffsetOf(header,"sizeInBytes").ToInt32()!=4 ||
                       !callback.IsPublic || invoke.ReturnType!=typeof(long?) || args.Length!=2 ||
                       args[0].ParameterType!=device || args[1].ParameterType!=header.MakePointerType() ||
                       commands.GetAddMethod()==null || commands.GetRemoveMethod()==null)
                        throw new NotSupportedException();

                    // Delegate binding cannot substitute IntPtr for InputDeviceCommand*.
                    // Keep the exact public signature and borrow the pointer only during dispatch.
                    var bridge=new DynamicMethod("ObserveOwnedCommand",typeof(long?),
                        new[]{typeof(Feedback),device,header.MakePointerType()},typeof(Feedback));
                    var il=bridge.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Conv_I);
                    il.Emit(OpCodes.Call,typeof(Feedback).GetMethod("Observe",BindingFlags.NonPublic|BindingFlags.Instance));
                    il.Emit(OpCodes.Ret);
                    handler=bridge.CreateDelegate(callback,this);
                    commands.AddEventHandler(null,handler);
                }
                catch {Close("command_api_unavailable");}
            }

            public void Tick(GamepadFeedbackContext context)
            {
                if(!Active) return;
                if(!context.Enabled || !context.Focused || context.InMenu) Close("context_lost");
                else if(context.Session==0 || context.Session!=selected.Session) Close("session_changed");
                else if(context.Source==0 || context.Source!=selected.Source) Close("source_changed");
                else if(context.DeviceId<=0 || context.DeviceId!=selected.DeviceId) Close("wrong_slot");
                else
                {
                    int id=owner.FeedbackDeviceId;
                    if(id<=0) Close("ownership_lost");
                    else if(id!=selected.DeviceId) Close("wrong_slot");
                }
            }

            // InputSystem 1.4.1 Devices/Haptics/DualMotorRumbleCommand.cs:
            // internal payload, public command event. FourCC packs R in the high byte.
            // Never claim the command, including on malformed or unrelated traffic.
            long? Observe(object device,IntPtr command)
            {
                if(!Active || command==IntPtr.Zero) return null;
                if(!Object.ReferenceEquals(owner.owned,device)) {++IgnoredDevices;return null;}
                try
                {
                    if(Marshal.ReadInt32(command)!=0x524D424C) return null;
                    Tick(selected);
                    if(!Active) return null;
                    if(Marshal.ReadInt32(command,4)!=16) {Reject();return null;}
                    Marshal.Copy(new IntPtr(command.ToInt64()+8),speedsBuffer,0,2);
                    float leftSpeed=speedsBuffer[0], rightSpeed=speedsBuffer[1];
                    if(!Finite(leftSpeed) || !Finite(rightSpeed)) {Reject();return null;}
                    ++Accepted;
                    Conversion="low_left_high_right";
                    if(output!=null)
                    {
                        OutputStatus="idle";
                        Apply(FeedbackHand.Left,leftSpeed,80,ref left);
                        if(Active) Apply(FeedbackHand.Right,rightSpeed,160,ref right);
                    }
                }
                catch {Close("command_failed");}
                return null;
            }

            static bool Finite(float value) {return !Single.IsNaN(value) && !Single.IsInfinity(value);}
            void Reject()
            {
                Conversion="unsupported";
                StopBoth();
            }

            // No duration or Hz in RMBL. One replacement pulse per positive
            // channel per command. No implicit refresh of a latched game value.
            void Apply(FeedbackHand hand,float speed,int hz,ref bool pending)
            {
                if(speed<=0) {Stop(hand,ref pending);return;}
                pending=true;
                bool sent=false;
                try {sent=output.Pulse(hand,Math.Min(1f,speed),hz,100);}
                catch {}
                if(!sent)
                {
                    OutputStatus="unavailable";
                    Stop(hand,ref pending);
                }
                else if(OutputStatus!="unavailable") OutputStatus="pulse_requested";
            }

            void Stop(FeedbackHand hand,ref bool pending)
            {
                if(!pending) return;
                pending=false;
                try {if(output.Stop(hand)) return;}
                catch {}
                StopFailed=true;
            }
            void StopBoth()
            {
                Stop(FeedbackHand.Left,ref left);
                Stop(FeedbackHand.Right,ref right);
            }
            internal void Close(string reason)
            {
                if(!Active) return;
                Active=false;
                Reason=reason;
                if(handler!=null)
                    try {commands.RemoveEventHandler(null,handler);}
                    catch {DetachFailed=true;}
                StopBoth();
                if(Object.ReferenceEquals(owner.feedback,this)) owner.feedback=null;
            }
            public void Dispose() {Close("disabled");}
        }
    }
}
