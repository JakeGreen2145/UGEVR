using System;
using System.Collections;
using System.Reflection;
using System.Reflection.Emit;

namespace Ugevr
{
    // Outer 1.4.1 compatibility is deliberately separate from the generic state policy.
    // The prefix is the inspected game's public-device-name compatibility rule, not hardware identity.
    public sealed partial class PublicOwnedGamepad : IOwnedDualCancelGamepad
    {
        partial void EndFeedback();
        internal delegate void ReadVectorDelegate(object stickControl, out float x, out float y);
        delegate void QueueStateDelegate(object device, uint buttonBits, float leftX, float leftY, float rightX, float rightY, float trigger);
        static readonly MethodInfo BindStaticMethod = typeof(PublicOwnedGamepad).GetMethod("BindStaticGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindStaticEnumerableMethod = typeof(PublicOwnedGamepad).GetMethod("BindStaticEnumerableGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindStaticStringToObjectMethod = typeof(PublicOwnedGamepad).GetMethod("BindStaticStringToObjectGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindInstanceMethod = typeof(PublicOwnedGamepad).GetMethod("BindInstanceGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindStringMethod = typeof(PublicOwnedGamepad).GetMethod("BindStringGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindBoolMethod = typeof(PublicOwnedGamepad).GetMethod("BindBoolGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindFloatMethod = typeof(PublicOwnedGamepad).GetMethod("BindFloatGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        readonly string unavailable;
        readonly Type padType,stateType,descriptionType,vectorType;
        readonly PropertyInfo current,added,enabled,layout,description,serial,devices,selectedButton,stick,pressed;
        readonly Func<object> getCurrent;
        readonly Func<IEnumerable> getDevices;
        readonly Func<string,object> invokeLoad;
        readonly Func<object,string> getLayout,invokeToJson;
        readonly Func<object,object> getSelectedButton,getStick,getLookStick,getTriggerControl,getEastButton,getStartButton,getSouthButton;
        readonly Func<object,bool> getAdded,getEnabled,getPressed;
        readonly Func<object,float> invokeReadTrigger;
        readonly ReadVectorDelegate invokeReadVector;
        readonly QueueStateDelegate invokeQueueState;
        readonly object reusableState,reusableLeftVec,reusableRightVec;
        readonly MethodInfo register,load,removeLayout,add,remove,makeCurrent,queue,readVector,toJson;
        readonly FieldInfo buttons,leftStick,vx,vy;
        readonly PropertyInfo lookStick;
        readonly FieldInfo rightStick,triggerState;
        readonly PropertyInfo triggerControl;
        readonly MethodInfo readTrigger;
        readonly bool dualState;
        readonly EventInfo deviceChanges,layoutChanges;
        readonly string identity,layoutName;
        readonly uint buttonMask;
        readonly PropertyInfo eastButton;
        readonly uint eastMask;
        readonly PropertyInfo startButton;
        readonly uint startMask;
        readonly PropertyInfo southButton;
        readonly uint southMask;
        readonly bool cancelState;
        Delegate deviceHandler,layoutHandler;
        object owned,prior;
        string definition;
        bool adding,registered,layoutConflict,currentConflict,subscribed,removed;
        string addFailureStage, addFailureType;
        public int AddFailures {get;private set;}
        public int RemoveFailures {get;private set;}
        public int LayoutRegistrationAttempts {get;private set;}
        public int LayoutRemovalAttempts {get;private set;}
        public string CurrentRestoration {get;private set;}
        public string UnavailableReason {get {return unavailable;}}
        public bool HasOwnedDevice {get {return owned!=null && !removed;}}
        public bool NeedsCleanup {get {return HasOwnedDevice || subscribed;}}
        // Removing our own layout also fires LayoutChanged(Removed).
        // A foreign change blocks removal and leaves registered set.
        public bool CleanupConfirmed {get {return removed && !registered && !subscribed &&
            !currentConflict && LayoutRemovalAttempts==1 && RemoveFailures==0 &&
            (CurrentRestoration=="not_required" || CurrentRestoration=="prior_restored");}}
        internal bool CanRetryFailedAdd
        {
            get
            {
                if(addFailureStage!="add_device" || owned!=null || prior!=null || !CleanupConfirmed ||
                   CurrentRestoration!="not_required") return false;
                try {return Current()==null && LayoutDefinition()==null;}
                catch {return false;}
            }
        }
        public string CleanupStatus {get;private set;}
        internal bool RequireExclusiveGameplay {get;set;}
        internal string GameplayRefusal {get;private set;}

        // current can change on event processing and does not identify the game's
        // paired player. Even an idle, non-current pad can still feed that player.
        void CheckGameplayDevices()
        {
            if(!RequireExclusiveGameplay) return;
            if(GameplayRefusal==null)
            {
                try
                {
                    object selected=Current();
                    if(selected!=null && !Object.ReferenceEquals(selected,owned))
                        GameplayRefusal="competing_gamepad_disconnect_and_restart";
                    else
                    {
                        int count=0;
                        foreach(object device in getDevices())
                        {
                            if(++count>256) {GameplayRefusal="gamepad_inventory_unconfirmed";break;}
                            if(padType.IsInstanceOfType(device) && !Object.ReferenceEquals(device,owned))
                            {GameplayRefusal="competing_gamepad_disconnect_and_restart";break;}
                        }
                    }
                }
                catch {GameplayRefusal="gamepad_inventory_unconfirmed";}
            }
            if(GameplayRefusal==null) return;
            currentConflict=true;
            throw new InvalidOperationException(GameplayRefusal);
        }
        internal static string DeviceLayoutName(string prefix,string token)
        {
            // Input System 1.0.2 parses trailing digits as Int32 when any peer exists.
            return prefix+token+"Pad";
        }
        PublicOwnedGamepad(string reason) {unavailable=reason;CleanupStatus="not_created";}
        internal PublicOwnedGamepad(Assembly assembly,bool pinnedTokens,string prefix,OwnedGamepadButton target)
            :this(assembly,pinnedTokens,prefix,target,false) {}
        internal PublicOwnedGamepad(Assembly assembly,bool pinnedTokens,string prefix,OwnedGamepadButton target,bool dualState)
            :this(assembly,pinnedTokens,prefix,target,dualState,false) {}
        internal PublicOwnedGamepad(Assembly assembly,bool pinnedTokens,string prefix,OwnedGamepadButton target,bool dualState,bool cancelState,bool triggerConfirm=false,bool analog=false,bool pause=false)
        {
            if(analog && !(triggerConfirm && cancelState)) throw new ArgumentException("Select the paired trigger backend.");
            if(triggerConfirm && (!dualState || target!=OwnedGamepadButton.West))
                throw new ArgumentException("Trigger confirm requires the dual West/South backend.");
            if(cancelState && (!dualState || target!=OwnedGamepadButton.West))throw new ArgumentException("Cancel state requires the explicit dual West/East backend.");
            this.cancelState=cancelState;
            this.dualState=dualState;
            unavailable="";CleanupStatus="not_created";
            var token=Guid.NewGuid().ToString("N");
            identity="ugevr-synthetic-"+token;
            if(String.IsNullOrEmpty(prefix) || prefix.Length>64) throw new ArgumentException("Invalid owned layout prefix.");
            foreach(char c in prefix) if(!((c>='A' && c<='Z') || (c>='a' && c<='z') || (c>='0' && c<='9') || c=='_')) throw new ArgumentException("Invalid owned layout prefix.");
            layoutName=DeviceLayoutName(prefix,token);
            padType=assembly.GetType("UnityEngine.InputSystem.Gamepad",true);
            stateType=assembly.GetType("UnityEngine.InputSystem.LowLevel.GamepadState",true);
            descriptionType=assembly.GetType("UnityEngine.InputSystem.Layouts.InputDeviceDescription",true);
            Type device=assembly.GetType("UnityEngine.InputSystem.InputDevice",true),hub=assembly.GetType("UnityEngine.InputSystem.InputSystem",true);
            Type button=assembly.GetType("UnityEngine.InputSystem.Controls.ButtonControl",true),stickType=assembly.GetType("UnityEngine.InputSystem.Controls.StickControl",true);
            current=Property(padType,"current",true,padType);added=Property(device,"added",false,typeof(bool));enabled=Property(device,"enabled",false,typeof(bool));
            layout=Property(device,"layout",false,typeof(string));description=Property(device,"description",false,descriptionType);serial=Property(descriptionType,"serial",false,typeof(string));
            devices=hub.GetProperty("devices",BindingFlags.Public|BindingFlags.Static);
            if(devices==null || !typeof(IEnumerable).IsAssignableFrom(devices.PropertyType)) throw new InvalidOperationException("Public device enumeration unavailable.");
            if(target!=OwnedGamepadButton.South && target!=OwnedGamepadButton.West) throw new ArgumentException("Unsupported owned gamepad button.");
            selectedButton=Property(padType,target==OwnedGamepadButton.South?"buttonSouth":"buttonWest",false,button);
            if(pinnedTokens && selectedButton.GetGetMethod(false).MetadataToken!=(target==OwnedGamepadButton.South?0x06000446:0x06000442)) throw new InvalidOperationException("Public button read changed.");
            stick=Property(padType,"leftStick",false,stickType);pressed=Property(button,"isPressed",false,typeof(bool));
            buttons=Field(stateType,"buttons",typeof(uint),pinnedTokens?0x040004c8:0);
            leftStick=stateType.GetField("leftStick",BindingFlags.Public|BindingFlags.Instance);
            if(leftStick==null || (pinnedTokens && leftStick.MetadataToken!=0x040004c9)) throw new InvalidOperationException("Public GamepadState shape changed.");
            vectorType=leftStick.FieldType;if(vectorType.FullName!="UnityEngine.Vector2" || !vectorType.IsValueType) throw new InvalidOperationException("Public stick state type changed.");
            if(dualState)
            {
                if(pinnedTokens && stick.GetGetMethod(false).MetadataToken!=0x06000458) throw new InvalidOperationException("Public left stick read changed.");
                lookStick=Property(padType,"rightStick",false,stickType);
                if(pinnedTokens && lookStick.GetGetMethod(false).MetadataToken!=0x0600045a) throw new InvalidOperationException("Public right stick read changed.");
                rightStick=Field(stateType,"rightStick",vectorType,pinnedTokens?0x040004ca:0);
            }
            vx=Field(vectorType,"x",typeof(float),0);vy=Field(vectorType,"y",typeof(float),0);
            readVector=stickType.GetMethod("ReadUnprocessedValue",Type.EmptyTypes);
            if(readVector==null || !readVector.IsPublic || readVector.ReturnType!=vectorType || (pinnedTokens && readVector.MetadataToken!=0x060003c4)) throw new InvalidOperationException("Public stick read unavailable.");
            Type enumType=assembly.GetType("UnityEngine.InputSystem.LowLevel.GamepadButton",true);
            if(!enumType.IsEnum) throw new InvalidOperationException("Public button enum unavailable.");
            int bit=Convert.ToInt32(Enum.Parse(enumType,target.ToString(),false));
            if(bit<0 || bit>=32) throw new InvalidOperationException("Invalid selected button bit.");
            if(pinnedTokens && bit!=(target==OwnedGamepadButton.South?6:7)) throw new InvalidOperationException("Public button enum value changed.");
            buttonMask=1u<<bit;
            var enumField=enumType.GetField(target.ToString(),BindingFlags.Public|BindingFlags.Static);
            if(enumField==null || !enumField.IsLiteral || (pinnedTokens && enumField.MetadataToken!=(target==OwnedGamepadButton.South?0x040004d4:0x040004d5))) throw new InvalidOperationException("Public button enum changed.");
            if(analog)
            {
                triggerState=Field(stateType,"rightTrigger",typeof(float),pinnedTokens?0x040004cc:0);
                triggerControl=Property(padType,"rightTrigger",false,button);
                readTrigger=button.GetMethod("ReadUnprocessedValue",Type.EmptyTypes);
                if(readTrigger==null || !readTrigger.IsPublic || readTrigger.IsStatic || readTrigger.ReturnType!=typeof(float) ||
                   (pinnedTokens && (triggerControl.GetGetMethod(false).MetadataToken!=0x0600045e ||
                                     readTrigger.MetadataToken!=0x060003c4)))
                    throw new InvalidOperationException("Public analog trigger read changed.");
            }
            if(triggerConfirm)
            {
                southButton=Property(padType,"buttonSouth",false,button);
                int southBit=Convert.ToInt32(Enum.Parse(enumType,"South",false));
                var field=enumType.GetField("South",BindingFlags.Public|BindingFlags.Static);
                if(southBit<0 || southBit>=32 || southBit==bit || field==null || !field.IsLiteral ||
                    pinnedTokens && (southButton.GetGetMethod(false).MetadataToken!=0x06000446 ||
                        southBit!=6 || field.MetadataToken!=0x040004d4))
                    throw new InvalidOperationException("Public South control changed.");
                southMask=1u<<southBit;
            }
            if(cancelState)
            {
                eastButton=Property(padType,"buttonEast",false,button);
                if(pinnedTokens && eastButton.GetGetMethod(false).MetadataToken!=0x06000448)throw new InvalidOperationException("Public East read changed.");
                int eastBit=Convert.ToInt32(Enum.Parse(enumType,"East",false));var eastField=enumType.GetField("East",BindingFlags.Public|BindingFlags.Static);
                if(eastBit<0 || eastBit>=32 || eastBit==bit || (1u<<eastBit)==southMask || eastField==null || !eastField.IsLiteral || pinnedTokens && (eastBit!=5 || eastField.MetadataToken!=0x040004d3))throw new InvalidOperationException("Public East enum changed.");
                eastMask=1u<<eastBit;
            }
            if(pause)
            {
                if(!analog) throw new ArgumentException("Pause requires the analog backend.");
                startButton=Property(padType,"startButton",false,button);
                var field=enumType.GetField("Start",BindingFlags.Public|BindingFlags.Static);
                if(field==null || !field.IsLiteral || Convert.ToInt32(field.GetRawConstantValue())!=12 ||
                    pinnedTokens && (field.MetadataToken!=0x040004da || startButton.GetGetMethod(false).MetadataToken!=0x0600044e))
                    throw new InvalidOperationException("Public Start control changed.");
                startMask=1u<<12;
                if((startMask & (buttonMask|southMask|eastMask))!=0) throw new InvalidOperationException("Overlapping Start control.");
            }
            Type matcher=assembly.GetType("UnityEngine.InputSystem.Layouts.InputDeviceMatcher",true);
            register=Method(hub,"RegisterLayout",new[]{typeof(string),typeof(string),typeof(Nullable<>).MakeGenericType(matcher)},typeof(void),true,pinnedTokens?0x0600031b:0);
            load=Method(hub,"LoadLayout",new[]{typeof(string)},assembly.GetType("UnityEngine.InputSystem.Layouts.InputControlLayout",true),true,pinnedTokens?0x06000325:0);
            toJson=Method(load.ReturnType,"ToJson",Type.EmptyTypes,typeof(string),false,pinnedTokens?0x06000ebc:0);
            removeLayout=Method(hub,"RemoveLayout",new[]{typeof(string)},typeof(void),true,pinnedTokens?0x06000321:0);
            add=Method(hub,"AddDevice",new[]{descriptionType},device,true,pinnedTokens?0x06000339:0);
            remove=Method(hub,"RemoveDevice",new[]{device},typeof(void),true,pinnedTokens?0x0600033b:0);
            makeCurrent=Method(padType,"MakeCurrent",Type.EmptyTypes,typeof(void),false,pinnedTokens?0x0600046d:0);
            MethodInfo generic=null;
            foreach(MethodInfo m in hub.GetMethods(BindingFlags.Public|BindingFlags.Static))
                if(m.Name=="QueueStateEvent" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length==1 && (!pinnedTokens || m.MetadataToken==0x0600035d)) {generic=m;break;}
            if(generic==null || !stateType.IsValueType || !stateType.IsPublic) throw new InvalidOperationException("Public typed state queue unavailable.");
            queue=generic.MakeGenericMethod(stateType);var qp=queue.GetParameters();
            if(queue.ReturnType!=typeof(void) || qp.Length!=3 || qp[0].ParameterType!=device || qp[1].ParameterType!=stateType || qp[2].ParameterType!=typeof(double)) throw new InvalidOperationException("Public typed queue shape changed.");
            deviceChanges=hub.GetEvent("onDeviceChange",BindingFlags.Public|BindingFlags.Static);layoutChanges=hub.GetEvent("onLayoutChange",BindingFlags.Public|BindingFlags.Static);
            if(deviceChanges==null || layoutChanges==null) throw new InvalidOperationException("Public ownership observers unavailable.");
            getCurrent=BindStatic(current.GetGetMethod(false),padType);
            getDevices=BindStaticEnumerable(devices.GetGetMethod(false),devices.PropertyType);
            getLayout=BindString(layout.GetGetMethod(false),device);
            invokeLoad=BindStaticStringToObject(load,load.ReturnType);
            invokeToJson=BindString(toJson,load.ReturnType);
            getSelectedButton=BindInstance(selectedButton.GetGetMethod(false),padType,button);
            getStick=BindInstance(stick.GetGetMethod(false),padType,stickType);
            if(lookStick!=null) getLookStick=BindInstance(lookStick.GetGetMethod(false),padType,stickType);
            if(triggerControl!=null) getTriggerControl=BindInstance(triggerControl.GetGetMethod(false),padType,button);
            if(eastButton!=null) getEastButton=BindInstance(eastButton.GetGetMethod(false),padType,button);
            if(startButton!=null) getStartButton=BindInstance(startButton.GetGetMethod(false),padType,button);
            if(southButton!=null) getSouthButton=BindInstance(southButton.GetGetMethod(false),padType,button);
            getAdded=BindBool(added.GetGetMethod(false),device);
            getEnabled=BindBool(enabled.GetGetMethod(false),device);
            getPressed=BindBool(pressed.GetGetMethod(false),button);
            if(readTrigger!=null) invokeReadTrigger=BindFloat(readTrigger,button);
            invokeReadVector=TryBindReadVector(stickType,readVector,vectorType,vx,vy);
            invokeQueueState=TryBindQueueState(device,stateType,vectorType,buttons,leftStick,rightStick,triggerState,vx,vy,queue);
            if(invokeQueueState==null)
            {
                reusableState=Activator.CreateInstance(stateType);
                reusableLeftVec=Activator.CreateInstance(vectorType);
                if(dualState) reusableRightVec=Activator.CreateInstance(vectorType);
            }
        }
        static Func<object> BindStatic(MethodInfo getter,Type resultType)
        {return (Func<object>)BindStaticMethod.MakeGenericMethod(resultType).Invoke(null,new object[]{getter});}
        static Func<object> BindStaticGeneric<TResult>(MethodInfo getter) where TResult : class
        {var typed=(Func<TResult>)Delegate.CreateDelegate(typeof(Func<TResult>),getter);return delegate { return typed(); };}
        static Func<IEnumerable> BindStaticEnumerable(MethodInfo getter,Type resultType)
        {return (Func<IEnumerable>)BindStaticEnumerableMethod.MakeGenericMethod(resultType).Invoke(null,new object[]{getter});}
        static Func<IEnumerable> BindStaticEnumerableGeneric<TResult>(MethodInfo getter) where TResult : IEnumerable
        {var typed=(Func<TResult>)Delegate.CreateDelegate(typeof(Func<TResult>),getter);return delegate { return typed(); };}
        static Func<string,object> BindStaticStringToObject(MethodInfo method,Type resultType)
        {return (Func<string,object>)BindStaticStringToObjectMethod.MakeGenericMethod(resultType).Invoke(null,new object[]{method});}
        static Func<string,object> BindStaticStringToObjectGeneric<TResult>(MethodInfo method) where TResult : class
        {var typed=(Func<string,TResult>)Delegate.CreateDelegate(typeof(Func<string,TResult>),method);return delegate(string arg) { return typed(arg); };}
        static Func<object,object> BindInstance(MethodInfo getter,Type instanceType,Type resultType)
        {return (Func<object,object>)BindInstanceMethod.MakeGenericMethod(instanceType,resultType).Invoke(null,new object[]{getter});}
        static Func<object,object> BindInstanceGeneric<TInstance,TResult>(MethodInfo getter) where TResult : class
        {var typed=(Func<TInstance,TResult>)Delegate.CreateDelegate(typeof(Func<TInstance,TResult>),getter);return delegate(object target) { return typed((TInstance)target); };}
        static Func<object,string> BindString(MethodInfo getter,Type instanceType)
        {return (Func<object,string>)BindStringMethod.MakeGenericMethod(instanceType).Invoke(null,new object[]{getter});}
        static Func<object,string> BindStringGeneric<TInstance>(MethodInfo getter)
        {var typed=(Func<TInstance,string>)Delegate.CreateDelegate(typeof(Func<TInstance,string>),getter);return delegate(object target) { return typed((TInstance)target); };}
        static Func<object,bool> BindBool(MethodInfo getter,Type instanceType)
        {return (Func<object,bool>)BindBoolMethod.MakeGenericMethod(instanceType).Invoke(null,new object[]{getter});}
        static Func<object,bool> BindBoolGeneric<TInstance>(MethodInfo getter)
        {var typed=(Func<TInstance,bool>)Delegate.CreateDelegate(typeof(Func<TInstance,bool>),getter);return delegate(object target) { return typed((TInstance)target); };}
        static Func<object,float> BindFloat(MethodInfo getter,Type instanceType)
        {return (Func<object,float>)BindFloatMethod.MakeGenericMethod(instanceType).Invoke(null,new object[]{getter});}
        static Func<object,float> BindFloatGeneric<TInstance>(MethodInfo getter)
        {var typed=(Func<TInstance,float>)Delegate.CreateDelegate(typeof(Func<TInstance,float>),getter);return delegate(object target) { return typed((TInstance)target); };}
        internal static ReadVectorDelegate TryBindReadVector(Type stickType,MethodInfo readVector,Type vectorType,FieldInfo vx,FieldInfo vy)
        {
            try
            {
                var method=new DynamicMethod("UgevrReadVector",typeof(void),
                    new[]{typeof(object),typeof(float).MakeByRefType(),typeof(float).MakeByRefType()},
                    typeof(PublicOwnedGamepad).Module,true);
                var il=method.GetILGenerator();
                var vec=il.DeclareLocal(vectorType);
                if(readVector.IsStatic)
                {
                    il.Emit(OpCodes.Call,readVector);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass,stickType);
                    il.Emit(OpCodes.Callvirt,readVector);
                }
                il.Emit(OpCodes.Stloc,vec);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca,vec);
                il.Emit(OpCodes.Ldfld,vx);
                il.Emit(OpCodes.Stind_R4);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloca,vec);
                il.Emit(OpCodes.Ldfld,vy);
                il.Emit(OpCodes.Stind_R4);
                il.Emit(OpCodes.Ret);
                return (ReadVectorDelegate)method.CreateDelegate(typeof(ReadVectorDelegate));
            }
            catch { return null; }
        }
        static QueueStateDelegate TryBindQueueState(Type deviceType,Type stateType,Type vectorType,
            FieldInfo buttons,FieldInfo leftStick,FieldInfo rightStick,FieldInfo triggerState,
            FieldInfo vx,FieldInfo vy,MethodInfo queue)
        {
            try
            {
                var method=new DynamicMethod("UgevrQueueState",typeof(void),
                    new[]{typeof(object),typeof(uint),typeof(float),typeof(float),typeof(float),typeof(float),typeof(float)},
                    typeof(PublicOwnedGamepad).Module,true);
                var il=method.GetILGenerator();
                var state=il.DeclareLocal(stateType);
                var vec=il.DeclareLocal(vectorType);
                il.Emit(OpCodes.Ldloca,state);
                il.Emit(OpCodes.Initobj,stateType);
                il.Emit(OpCodes.Ldloca,state);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld,buttons);
                il.Emit(OpCodes.Ldloca,vec);
                il.Emit(OpCodes.Initobj,vectorType);
                il.Emit(OpCodes.Ldloca,vec);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Stfld,vx);
                il.Emit(OpCodes.Ldloca,vec);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Stfld,vy);
                il.Emit(OpCodes.Ldloca,state);
                il.Emit(OpCodes.Ldloc,vec);
                il.Emit(OpCodes.Stfld,leftStick);
                if(rightStick!=null)
                {
                    il.Emit(OpCodes.Ldloca,vec);
                    il.Emit(OpCodes.Initobj,vectorType);
                    il.Emit(OpCodes.Ldloca,vec);
                    il.Emit(OpCodes.Ldarg_S,(byte)4);
                    il.Emit(OpCodes.Stfld,vx);
                    il.Emit(OpCodes.Ldloca,vec);
                    il.Emit(OpCodes.Ldarg_S,(byte)5);
                    il.Emit(OpCodes.Stfld,vy);
                    il.Emit(OpCodes.Ldloca,state);
                    il.Emit(OpCodes.Ldloc,vec);
                    il.Emit(OpCodes.Stfld,rightStick);
                }
                if(triggerState!=null)
                {
                    il.Emit(OpCodes.Ldloca,state);
                    il.Emit(OpCodes.Ldarg_S,(byte)6);
                    il.Emit(OpCodes.Stfld,triggerState);
                }
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,deviceType);
                il.Emit(OpCodes.Ldloc,state);
                il.Emit(OpCodes.Ldc_R8,-1.0);
                il.Emit(OpCodes.Call,queue);
                il.Emit(OpCodes.Ret);
                return (QueueStateDelegate)method.CreateDelegate(typeof(QueueStateDelegate));
            }
            catch { return null; }
        }
        public static IOwnedGamepad Unavailable(string reason) {return new PublicOwnedGamepad(reason);}
        public static IOwnedGamepad Create(string prefix,OwnedGamepadButton target)
        {return CreateBackend(prefix,target,false);}
        public static IOwnedDualGamepad CreateDual(string prefix,OwnedGamepadButton target,bool triggerConfirm=false,bool triggerCancel=false,bool analog=false,bool pause=false)
        {return (IOwnedDualGamepad)CreateBackend(prefix,target,true,triggerCancel,triggerConfirm,analog,pause);}
        static IOwnedGamepad CreateBackend(string prefix,OwnedGamepadButton target,bool dualState)
            {return CreateBackend(prefix,target,dualState,false);}
        public static IOwnedDualCancelGamepad CreateDualCancel(string prefix)
            {return (IOwnedDualCancelGamepad)CreateBackend(prefix,OwnedGamepadButton.West,true,true);}
        static IOwnedGamepad CreateBackend(string prefix,OwnedGamepadButton target,bool dualState,bool cancelState,bool triggerConfirm=false,bool analog=false,bool pause=false)
        {
            try
            {
                foreach(Assembly a in AppDomain.CurrentDomain.GetAssemblies()) if(a.GetName().Name=="Unity.InputSystem")
                {
                    if(!PublicKeyboardEReader.MatchesIdentity(a.GetName(),a.ManifestModule.ModuleVersionId)) return new PublicOwnedGamepad("assembly_identity_mismatch");
                    return new PublicOwnedGamepad(a,true,prefix,target,dualState,cancelState,triggerConfirm,analog,pause);
                }
                return new PublicOwnedGamepad("assembly_not_loaded");
            }
            catch {return new PublicOwnedGamepad("public_api_shape_unavailable");}
        }
        static PropertyInfo Property(Type type,string name,bool isStatic,Type result)
        {
            var p=type.GetProperty(name,BindingFlags.Public|(isStatic?BindingFlags.Static:BindingFlags.Instance));
            if(p==null || p.PropertyType!=result || p.GetIndexParameters().Length!=0 || p.GetGetMethod(false)==null || p.GetGetMethod(false).IsStatic!=isStatic) throw new InvalidOperationException("Public property shape changed.");return p;
        }
        static FieldInfo Field(Type type,string name,Type result,int token)
        {
            var f=type.GetField(name,BindingFlags.Public|BindingFlags.Instance);if(f==null || f.FieldType!=result || (token!=0 && f.MetadataToken!=token)) throw new InvalidOperationException("Public state field changed.");return f;
        }
        static MethodInfo Method(Type type,string name,Type[] parameters,Type result,bool isStatic,int token)
        {
            var m=type.GetMethod(name,BindingFlags.Public|(isStatic?BindingFlags.Static:BindingFlags.Instance),null,parameters,null);
            if(m==null || m.ReturnType!=result || m.IsStatic!=isStatic || (token!=0 && m.MetadataToken!=token)) throw new InvalidOperationException("Public method shape changed.");return m;
        }
        object Current() {return getCurrent();}
        bool Added(object d) {return d!=null && getAdded(d);}
        readonly object[] queueArgs = new object[] { null, null, -1.0 };
        string LayoutDefinition()
        {
            var value=invokeLoad(layoutName);return value==null?null:invokeToJson(value);
        }
        void Subscribe()
        {
            var args=deviceChanges.EventHandlerType.GetGenericArguments();
            var callback=GetType().GetMethod("DeviceChanged",BindingFlags.NonPublic|BindingFlags.Instance).MakeGenericMethod(args);
            deviceHandler=Delegate.CreateDelegate(deviceChanges.EventHandlerType,this,callback);
            var change=layoutChanges.EventHandlerType.GetGenericArguments()[1];
            callback=GetType().GetMethod("LayoutChanged",BindingFlags.NonPublic|BindingFlags.Instance).MakeGenericMethod(change);
            layoutHandler=Delegate.CreateDelegate(layoutChanges.EventHandlerType,this,callback);
            deviceChanges.AddEventHandler(null,deviceHandler);subscribed=true;layoutChanges.AddEventHandler(null,layoutHandler);
        }
        void DeviceChanged<TDevice,TChange>(TDevice d,TChange change)
        {
            try
            {
                object value=d;
                if(owned!=null && Object.ReferenceEquals(value,owned) &&
                    (change.ToString()=="Removed" || change.ToString()=="Disconnected" || change.ToString()=="Disabled"))
                    EndFeedback();
                if(adding && change.ToString()=="Added" && value!=null && padType.IsInstanceOfType(value) &&
                    (string)layout.GetValue(value,null)==layoutName && (string)serial.GetValue(description.GetValue(value,null),null)==identity)
                {
                    if(owned!=null && !Object.ReferenceEquals(owned,value)) {layoutConflict=true;return;}
                    // Captured before AddDevice returns, including add-then-throw paths.
                    owned=value;
                }
            }
            catch {layoutConflict=true;}
        }
        void LayoutChanged<TChange>(string name,TChange change)
        {
            if(name==layoutName && change.ToString()!="Added") {layoutConflict=true;EndFeedback();}
        }
        void SetDescription(object value,string name,string text)
        {
            var p=descriptionType.GetProperty(name,BindingFlags.Public|BindingFlags.Instance);
            if(p==null || p.PropertyType!=typeof(string) || p.GetSetMethod(false)==null) throw new InvalidOperationException("Public description setter unavailable.");p.SetValue(value,text,null);
        }
        public void Add(bool preferOwned)
        {
            if(unavailable.Length!=0 || registered || owned!=null) throw new InvalidOperationException("Device creation unavailable or already attempted.");
            CheckGameplayDevices();
            prior=Current();if(prior!=null && !preferOwned) {CleanupStatus="refused_existing_current_gamepad";throw new InvalidOperationException("Existing current gamepad requires explicit prefer-owned policy.");}
            if(LayoutDefinition()!=null) {CleanupStatus="refused_unowned_layout_collision";throw new InvalidOperationException("Unowned layout collision.");}
            Subscribe();
            string stage="register_layout";
            try
            {
                // Public matcher JSON has no serial field. Use a unique synthetic interface per creation.
                string json="{\"name\":\""+layoutName+"\",\"extend\":\"Gamepad\",\"displayName\":\"UGEVR synthetic diagnostic gamepad\",\"device\":{\"interface\":\"UGEVRVirtualGamepad_"+identity+"\",\"manufacturer\":\"UGEVR\"}}";
                ++LayoutRegistrationAttempts;registered=true;register.Invoke(null,new object[]{json,layoutName,null});
                stage="verify_layout";
                definition=LayoutDefinition();if(definition==null || layoutConflict) throw new InvalidOperationException("Layout registration changed externally.");
                stage="set_description";
                object desc=Activator.CreateInstance(descriptionType);
                SetDescription(desc,"interfaceName","UGEVRVirtualGamepad_"+identity);SetDescription(desc,"manufacturer","UGEVR");SetDescription(desc,"product","UGEVR synthetic diagnostic gamepad");SetDescription(desc,"serial",identity);SetDescription(desc,"capabilities","{}");
                // Registration can invoke game callbacks before AddDevice makes a pad current.
                stage="check_gameplay_devices";
                CheckGameplayDevices();
                stage="add_device";
                adding=true;object result=add.Invoke(null,new[]{desc});adding=false;
                stage="verify_identity";
                if(result==null || !padType.IsInstanceOfType(result) || (owned!=null && !Object.ReferenceEquals(result,owned))) throw new InvalidOperationException("Created device identity mismatch.");
                owned=result;
                stage="verify_added";
                if(!Added(owned)) throw new InvalidOperationException("Game removed the owned device.");
                stage="verify_enabled";
                if(!getEnabled(owned)) throw new InvalidOperationException("Game disabled the owned device.");
                stage="verify_device_layout";
                if(getLayout(owned)!=layoutName) throw new InvalidOperationException("Owned layout mismatch.");
                stage="verify_current";
                CheckGameplayDevices();
                object actual=Current();
                if(actual!=null && !Object.ReferenceEquals(actual,owned) && !Object.ReferenceEquals(actual,prior)) {currentConflict=true;throw new InvalidOperationException("External current gamepad changed during add.");}
                stage="make_current";
                makeCurrent.Invoke(owned,null);CleanupStatus="owned_device_added";
            }
            catch(Exception error)
            {
                addFailureStage=stage;adding=false;++AddFailures;CleanupStatus=owned==null?"add_outcome_unknown":"owned_add_failed";
                var inner=error is TargetInvocationException && error.InnerException!=null ? error.InnerException : error;
                // Only report a bounded category. Game messages can include private paths.
                addFailureType=inner is InvalidOperationException ? "invalid_operation" :
                    inner is ArgumentException ? "argument" : inner is NullReferenceException ? "null_reference" :
                    inner is NotSupportedException ? "unsupported" : "other";
                // The known unique registration can have completed before a public callback throws.
                // Preserve any observed replacement; never adopt its definition for deletion.
                if(registered && definition==null && !layoutConflict)
                    try {definition=LayoutDefinition();if(definition==null) registered=false;} catch { }
                throw;
            }
        }
        void ReadStick(object axis,out float x,out float y)
        {
            if(invokeReadVector!=null) { invokeReadVector(axis,out x,out y); return; }
            object v=readVector.Invoke(axis,null);
            x=(float)vx.GetValue(v);
            y=(float)vy.GetValue(v);
        }
        public OwnedPadState Read()
        {
            var s=new OwnedPadState();if(!HasOwnedDevice) return s;
            s.Added=Added(owned);if(!s.Added) return s;
            s.Enabled=getEnabled(owned);s.Current=Object.ReferenceEquals(Current(),owned);
            if(!s.Current) currentConflict=true;
            object button=getSelectedButton(owned),axis=getStick(owned);
            s.ButtonDown=getPressed(button);
            float sx,sy;ReadStick(axis,out sx,out sy);
            s.X=sx;s.Y=sy;return s;
        }
        public void Queue(bool down,double x,double y)
        {QueueState(down,x,y,0,0);}
        public OwnedDualPadState ReadDual()
        {
            if(!dualState) throw new InvalidOperationException("Select the explicit dual state backend.");
            CheckGameplayDevices();
            var result=new OwnedDualPadState {Pad=Read()};if(!result.Pad.Added) return result;
            if(getTriggerControl!=null)
            {
                result.RightTrigger=invokeReadTrigger(getTriggerControl(owned));
                if(!(result.RightTrigger>=0 && result.RightTrigger<=1)) throw new InvalidOperationException("Invalid analog trigger readback.");
            }
            if(getEastButton!=null && getSouthButton!=null)result.EastDown=getPressed(getEastButton(owned));
            if(getStartButton!=null)result.StartDown=getPressed(getStartButton(owned));
            if(getSouthButton!=null)result.SouthDown=getPressed(getSouthButton(owned));
            float lx,ly;ReadStick(getLookStick(owned),out lx,out ly);
            result.LookX=lx;result.LookY=ly;return result;
        }
        public void QueueDual(bool down,double moveX,double moveY,double lookX,double lookY,bool south=false,bool east=false,double rightTrigger=0,bool pause=false)
        {
            if(!dualState) throw new InvalidOperationException("Select the explicit dual state backend.");
            if(south && southButton==null) throw new InvalidOperationException("Select the trigger confirm backend.");
            if(east && (eastButton==null || southButton==null)) throw new InvalidOperationException("Select the paired trigger backend.");
            if(pause && startButton==null) throw new InvalidOperationException("Select a Pause-enabled backend.");
            QueueState(down,moveX,moveY,lookX,lookY,east,south,rightTrigger,pause);
        }
        public OwnedDualCancelPadState ReadCancel()
        {
            if(!cancelState)throw new InvalidOperationException("Select the explicit cancel state backend.");
            var result=new OwnedDualCancelPadState {Dual=ReadDual()};if(result.Dual.Pad.Added)result.EastDown=getPressed(getEastButton(owned));return result;
        }
        public void QueueCancel(bool west,bool east,double moveX,double moveY,double lookX,double lookY)
        {if(!cancelState)throw new InvalidOperationException("Select the explicit cancel state backend.");QueueState(west,moveX,moveY,lookX,lookY,east);}
        static bool ValidStick(double value)
        {
            return !Double.IsNaN(value) && !Double.IsInfinity(value) && Math.Abs(value) <= 1.0;
        }
        void QueueState(bool down,double x,double y,double lookX,double lookY,bool east=false,bool south=false,double rightTrigger=0,bool pause=false)
        {
            CheckGameplayDevices();
            if(!HasOwnedDevice || !Added(owned) || layoutConflict || LayoutDefinition()!=definition) throw new InvalidOperationException("Owned device or layout changed.");
            if(!ValidStick(x) || !ValidStick(y) || !ValidStick(lookX) || !ValidStick(lookY)) throw new ArgumentException("Invalid stick state.");
            if(!(rightTrigger>=0 && rightTrigger<=1) || (rightTrigger!=0 && triggerState==null))
                throw new ArgumentException("Invalid or unsupported right trigger.");
            bool neutral=!pause && rightTrigger==0 && !down && !east && !south && x==0 && y==0 && lookX==0 && lookY==0;
            if(!Object.ReferenceEquals(Current(),owned)) currentConflict=true;
            if(!neutral && (!getEnabled(owned) || !Object.ReferenceEquals(Current(),owned))) {currentConflict=true;throw new InvalidOperationException("Current gamepad ownership changed.");}
            uint buttonBits=(down?buttonMask:0u)|(east?eastMask:0u)|(south?southMask:0u)|(pause?startMask:0u);
            if(invokeQueueState!=null)
            {
                invokeQueueState(owned,buttonBits,(float)x,(float)y,(float)lookX,(float)lookY,(float)rightTrigger);
                return;
            }
            object state=reusableState,v=reusableLeftVec;buttons.SetValue(state,buttonBits);vx.SetValue(v,(float)x);vy.SetValue(v,(float)y);leftStick.SetValue(state,v);
            if(dualState) {object look=reusableRightVec;vx.SetValue(look,(float)lookX);vy.SetValue(look,(float)lookY);rightStick.SetValue(state,look);}
            if(triggerState!=null) triggerState.SetValue(state,(float)rightTrigger);
            queueArgs[0]=owned;queueArgs[1]=state;
            try { queue.Invoke(null,queueArgs); }
            finally { queueArgs[0]=null;queueArgs[1]=null; }
        }
        public void Remove()
        {
            EndFeedback();
            try
            {
                bool wasCurrent=owned!=null && Object.ReferenceEquals(Current(),owned);
                if(owned!=null && Added(owned)) remove.Invoke(null,new[]{owned});
                if(owned!=null && Added(owned)) throw new InvalidOperationException("Owned removal not confirmed.");
                removed=true;
                // Gamepad.OnRemoved clears current only if it was this device. Never overwrite another current.
                CurrentRestoration="not_required";
                if(wasCurrent && !currentConflict && Current()==null && prior!=null && Added(prior) && getEnabled(prior))
                {makeCurrent.Invoke(prior,null);CurrentRestoration=Object.ReferenceEquals(Current(),prior)?"prior_restored":"external_current_preserved";}
                else if(currentConflict || Current()!=null) CurrentRestoration="external_current_preserved";
                else if(prior!=null) CurrentRestoration="prior_unavailable";
                bool other=false;int count=0;
                foreach(object d in getDevices())
                {
                    if(++count>256) {other=true;break;}
                    if(getLayout(d)==layoutName) {other=true;break;}
                }
                if(registered && !layoutConflict && !other && definition!=null && LayoutDefinition()==definition) {++LayoutRemovalAttempts;removeLayout.Invoke(null,new object[]{layoutName});registered=false;}
                CleanupStatus=(registered?"device_removed_layout_preserved":"owned_device_and_layout_removed")+";current="+CurrentRestoration+
                    ";addFailures="+AddFailures+";removeFailures="+RemoveFailures+";layoutRegisters="+LayoutRegistrationAttempts+";layoutRemoves="+LayoutRemovalAttempts+
                    (addFailureStage==null?"":";addFailureStage="+addFailureStage+";addFailureType="+addFailureType);
                Unsubscribe();
            }
            catch {++RemoveFailures;CleanupStatus="cleanup_unconfirmed";throw;}
        }
        void Unsubscribe()
        {
            if(!subscribed) return;
            deviceChanges.RemoveEventHandler(null,deviceHandler);layoutChanges.RemoveEventHandler(null,layoutHandler);subscribed=false;
        }
    }
}
