using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace Ugevr
{
    public sealed class PublicEngineEKeyboard : IEngineEKeyboard
    {
        internal delegate int CopyAllKeysDelegate(object keyboard,object[] destination);
        internal delegate void QueueKeyboardStateDelegate(object device,Array keys);
        static readonly MethodInfo BindStaticMethod=typeof(PublicEngineEKeyboard).GetMethod("BindStaticGeneric",BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindInstanceMethod=typeof(PublicEngineEKeyboard).GetMethod("BindInstanceGeneric",BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindBoolMethod=typeof(PublicEngineEKeyboard).GetMethod("BindBoolGeneric",BindingFlags.Static | BindingFlags.NonPublic);
        readonly string unavailable;
        readonly object original,eCode,imeCode;
        readonly int eNumeric,imeNumeric;
        readonly Type keyType;
        readonly object[] definedKeyValues=new object[256];
        readonly bool[] seenCodes=new bool[256];
        readonly object[] controlBuffer=new object[256];
        readonly List<object> heldBuffer=new List<object>();
        readonly object[] indexArgs=new object[1];
        readonly object[] oneArg=new object[1];
        readonly object[] queueArgs=new object[3];
        readonly Func<object> current;
        readonly Func<object,object> eKey,imeSelected;
        readonly Func<object,bool> enabled,added,down,press,release;
        readonly Func<object,int> getKeyCode;
        readonly CopyAllKeysDelegate copyAllKeys;
        readonly QueueKeyboardStateDelegate invokeQueueState;
        readonly PropertyInfo allKeys,code,count,item;
        readonly ConstructorInfo stateConstructor;
        readonly MethodInfo queue;
        public string UnavailableReason {get {return unavailable;}}
        PublicEngineEKeyboard(string reason) {unavailable=reason;}
        PublicEngineEKeyboard(Assembly assembly)
        {
            Type keyboard=assembly.GetType("UnityEngine.InputSystem.Keyboard",true);
            Type device=assembly.GetType("UnityEngine.InputSystem.InputDevice",true);
            Type key=assembly.GetType("UnityEngine.InputSystem.Controls.KeyControl",true);
            Type button=assembly.GetType("UnityEngine.InputSystem.Controls.ButtonControl",true);
            Type state=assembly.GetType("UnityEngine.InputSystem.LowLevel.KeyboardState",true);
            Type hub=assembly.GetType("UnityEngine.InputSystem.InputSystem",true);
            keyType=assembly.GetType("UnityEngine.InputSystem.Key",true);
            if(!keyType.IsEnum || Enum.GetUnderlyingType(keyType)!=typeof(int) || !state.IsValueType) throw new InvalidOperationException("Unexpected keyboard state shape.");
            eCode=Enum.Parse(keyType,"E",false);imeCode=Enum.Parse(keyType,"IMESelected",false);
            eNumeric=Convert.ToInt32(eCode,System.Globalization.CultureInfo.InvariantCulture);
            imeNumeric=Convert.ToInt32(imeCode,System.Globalization.CultureInfo.InvariantCulture);
            foreach(object enumValue in Enum.GetValues(keyType))
            {
                int numeric=Convert.ToInt32(enumValue,System.Globalization.CultureInfo.InvariantCulture);
                if(numeric>0 && numeric<definedKeyValues.Length) definedKeyValues[numeric]=enumValue;
            }
            ValidateCode(eCode);ValidateCode(imeCode);
            Type collection=assembly.GetType("UnityEngine.InputSystem.Utilities.ReadOnlyArray`1",true).MakeGenericType(key);
            current=BindStatic(Getter(keyboard,"current",keyboard,true,0x06000544).GetGetMethod(false),keyboard);
            eKey=BindInstance(Getter(keyboard,"eKey",key,false,0x060004d8).GetGetMethod(false),keyboard,key);
            allKeys=Getter(keyboard,"allKeys",collection,false,0x06000543);
            enabled=BindBool(Getter(device,"enabled",typeof(bool),false,0x06000476).GetGetMethod(false),device);
            added=BindBool(Getter(device,"added",typeof(bool),false,0x06000478).GetGetMethod(false),device);
            imeSelected=BindInstance(Getter(keyboard,"imeSelected",button,false,0x06000540).GetGetMethod(false),keyboard,button);
            code=Getter(key,"keyCode",keyType,false,0x06000f5c);
            down=BindBool(Getter(button,"isPressed",typeof(bool),false,0x06000f37).GetGetMethod(false),button);
            press=BindBool(Getter(button,"wasPressedThisFrame",typeof(bool),false,0x06000f38).GetGetMethod(false),button);
            release=BindBool(Getter(button,"wasReleasedThisFrame",typeof(bool),false,0x06000f39).GetGetMethod(false),button);
            count=Getter(collection,"Count",typeof(int),false,0x06001117);
            item=collection.GetProperty("Item",BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if(item==null || item.PropertyType!=key || item.GetIndexParameters().Length!=1 || item.GetIndexParameters()[0].ParameterType!=typeof(int) || item.GetGetMethod(false)==null || item.GetGetMethod(false).MetadataToken!=0x06001118)
                throw new InvalidOperationException("Unexpected public key collection shape.");
            stateConstructor=state.GetConstructor(new[]{keyType.MakeArrayType()});
            if(stateConstructor==null || stateConstructor.MetadataToken!=0x06000c86) throw new InvalidOperationException("Unexpected public keyboard state constructor.");
            MethodInfo generic=assembly.ManifestModule.ResolveMethod(0x0600035d) as MethodInfo;
            if(generic==null || generic.DeclaringType!=hub || generic.Name!="QueueStateEvent" || !generic.IsPublic || !generic.IsStatic || !generic.IsGenericMethodDefinition || generic.GetGenericArguments().Length!=1 || generic.ReturnType!=typeof(void))
                throw new InvalidOperationException("Unexpected public state queue.");
            queue=generic.MakeGenericMethod(state);ParameterInfo[] parameters=queue.GetParameters();
            if(parameters.Length!=3 || parameters[0].ParameterType!=device || parameters[1].ParameterType!=state || parameters[2].ParameterType!=typeof(double)) throw new InvalidOperationException("Unexpected public state queue parameters.");
            getKeyCode=TryBindKeyCode(key,code.GetGetMethod(false));
            copyAllKeys=TryBindCopyAllKeys(keyboard,allKeys.GetGetMethod(false),collection,count.GetGetMethod(false),item.GetGetMethod(false));
            invokeQueueState=TryBindQueueState(device,keyType.MakeArrayType(),stateConstructor,queue);
            original=current();
            unavailable=original==null?"keyboard_not_present":"";
        }
        internal static Func<object,int> TryBindKeyCode(Type keyControlType,MethodInfo getter)
        {
            try
            {
                var method=new DynamicMethod("UgevrKeyCode",typeof(int),new[]{typeof(object)},
                    typeof(PublicEngineEKeyboard).Module,true);
                var il=method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,keyControlType);
                il.Emit(OpCodes.Callvirt,getter);
                il.Emit(OpCodes.Ret);
                return (Func<object,int>)method.CreateDelegate(typeof(Func<object,int>));
            }
            catch { return null; }
        }
        internal static CopyAllKeysDelegate TryBindCopyAllKeys(Type keyboardType,MethodInfo allKeysGetter,Type collectionType,MethodInfo countGetter,MethodInfo itemGetter)
        {
            try
            {
                var method=new DynamicMethod("UgevrCopyAllKeys",typeof(int),new[]{typeof(object),typeof(object[])},
                    typeof(PublicEngineEKeyboard).Module,true);
                var il=method.GetILGenerator();
                var arr=il.DeclareLocal(collectionType);
                var len=il.DeclareLocal(typeof(int));
                var index=il.DeclareLocal(typeof(int));
                var done=il.DefineLabel();
                var loopHead=il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,keyboardType);
                il.Emit(OpCodes.Callvirt,allKeysGetter);
                il.Emit(OpCodes.Stloc,arr);
                if(collectionType.IsValueType)
                {
                    il.Emit(OpCodes.Ldloca,arr);
                    il.Emit(OpCodes.Call,countGetter);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc,arr);
                    il.Emit(OpCodes.Callvirt,countGetter);
                }
                il.Emit(OpCodes.Stloc,len);
                il.Emit(OpCodes.Ldloc,len);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ble,done);
                il.Emit(OpCodes.Ldloc,len);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Bge,done);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc,index);
                il.MarkLabel(loopHead);
                il.Emit(OpCodes.Ldloc,index);
                il.Emit(OpCodes.Ldloc,len);
                il.Emit(OpCodes.Bge,done);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc,index);
                if(collectionType.IsValueType)
                {
                    il.Emit(OpCodes.Ldloca,arr);
                    il.Emit(OpCodes.Ldloc,index);
                    il.Emit(OpCodes.Call,itemGetter);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc,arr);
                    il.Emit(OpCodes.Ldloc,index);
                    il.Emit(OpCodes.Callvirt,itemGetter);
                }
                il.Emit(OpCodes.Stelem_Ref);
                il.Emit(OpCodes.Ldloc,index);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc,index);
                il.Emit(OpCodes.Br,loopHead);
                il.MarkLabel(done);
                il.Emit(OpCodes.Ldloc,len);
                il.Emit(OpCodes.Ret);
                return (CopyAllKeysDelegate)method.CreateDelegate(typeof(CopyAllKeysDelegate));
            }
            catch { return null; }
        }
        internal static QueueKeyboardStateDelegate TryBindQueueState(Type deviceType,Type keyArrayType,ConstructorInfo ctor,MethodInfo queueMethod)
        {
            try
            {
                var method=new DynamicMethod("UgevrQueueKeyboardState",typeof(void),new[]{typeof(object),typeof(Array)},
                    typeof(PublicEngineEKeyboard).Module,true);
                var il=method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,deviceType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass,keyArrayType);
                il.Emit(OpCodes.Newobj,ctor);
                il.Emit(OpCodes.Ldc_R8,-1.0);
                il.Emit(OpCodes.Call,queueMethod);
                il.Emit(OpCodes.Ret);
                return (QueueKeyboardStateDelegate)method.CreateDelegate(typeof(QueueKeyboardStateDelegate));
            }
            catch { return null; }
        }
        static Func<object> BindStatic(MethodInfo getter,Type resultType)
        {return (Func<object>)BindStaticMethod.MakeGenericMethod(resultType).Invoke(null,new object[]{getter});}
        static Func<object> BindStaticGeneric<TResult>(MethodInfo getter) where TResult : class
        {var typed=(Func<TResult>)Delegate.CreateDelegate(typeof(Func<TResult>),getter);return delegate { return typed(); };}
        static Func<object,object> BindInstance(MethodInfo getter,Type instanceType,Type resultType)
        {return (Func<object,object>)BindInstanceMethod.MakeGenericMethod(instanceType,resultType).Invoke(null,new object[]{getter});}
        static Func<object,object> BindInstanceGeneric<TInstance,TResult>(MethodInfo getter) where TResult : class
        {var typed=(Func<TInstance,TResult>)Delegate.CreateDelegate(typeof(Func<TInstance,TResult>),getter);return delegate(object target) { return typed((TInstance)target); };}
        static Func<object,bool> BindBool(MethodInfo getter,Type instanceType)
        {return (Func<object,bool>)BindBoolMethod.MakeGenericMethod(instanceType).Invoke(null,new object[]{getter});}
        static Func<object,bool> BindBoolGeneric<TInstance>(MethodInfo getter)
        {var typed=(Func<TInstance,bool>)Delegate.CreateDelegate(typeof(Func<TInstance,bool>),getter);return delegate(object target) { return typed((TInstance)target); };}
        static PropertyInfo Getter(Type type,string name,Type result,bool isStatic,int token)
        {
            PropertyInfo property=type.GetProperty(name,BindingFlags.Public | BindingFlags.DeclaredOnly | (isStatic?BindingFlags.Static:BindingFlags.Instance));
            if(property==null || property.PropertyType!=result || property.GetIndexParameters().Length!=0) throw new InvalidOperationException("Unexpected public engine input property.");
            MethodInfo getter=property.GetGetMethod(false);
            if(getter==null || getter.IsStatic!=isStatic || (getter.IsVirtual && !getter.IsFinal) || (token!=0 && getter.MetadataToken!=token)) throw new InvalidOperationException("Unexpected public engine input getter.");
            return property;
        }
        public static IEngineEKeyboard Create()
        {
            try
            {
                foreach(Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if(assembly.GetName().Name!="Unity.InputSystem") continue;
                    if(!PublicKeyboardEReader.MatchesIdentity(assembly.GetName(),assembly.ManifestModule.ModuleVersionId)) return new PublicEngineEKeyboard("assembly_identity_mismatch");
                    return new PublicEngineEKeyboard(assembly);
                }
                return new PublicEngineEKeyboard("assembly_not_loaded");
            }
            catch {return new PublicEngineEKeyboard("public_api_shape_unavailable");}
        }
        int ValidateCode(object value)
        {
            return ValidateNumeric(Convert.ToInt32(value,System.Globalization.CultureInfo.InvariantCulture));
        }
        int ValidateNumeric(int numeric)
        {
            if(imeNumeric<=0 || imeNumeric>=256 || numeric<=0 || numeric>imeNumeric || definedKeyValues[numeric]==null) throw new InvalidOperationException("Unexpected key state bit.");
            return numeric;
        }
        int ReadKeyCode(object control)
        {
            if(getKeyCode!=null) return getKeyCode(control);
            return Convert.ToInt32(code.GetValue(control,null),System.Globalization.CultureInfo.InvariantCulture);
        }
        List<object> HeldNonE(out int controls,out int heldCount)
        {
            heldBuffer.Clear();
            Array.Clear(seenCodes,0,seenCodes.Length);
            int keys;
            if(copyAllKeys!=null)
            {
                int clearCount=controlBuffer.Length;
                try
                {
                    keys=copyAllKeys(original,controlBuffer);
                    if(keys<=0 || keys>=256) { clearCount=0; throw new InvalidOperationException("Key control bound exceeded."); }
                    clearCount=keys;
                    controls=keys+1;heldCount=0;
                    for(int i=0;i<keys;++i)
                    {
                        object control=controlBuffer[i];
                        if(control==null) throw new InvalidOperationException("Key control is unavailable.");
                        int numeric=ValidateNumeric(ReadKeyCode(control));
                        if(numeric==imeNumeric) throw new InvalidOperationException("IME state is outside the key collection.");
                        if(seenCodes[numeric]) throw new InvalidOperationException("Duplicate key state bit.");
                        seenCodes[numeric]=true;
                        if(!down(control)) continue;
                        ++heldCount;if(numeric!=eNumeric) heldBuffer.Add(definedKeyValues[numeric]);
                    }
                }
                finally { if(clearCount>0) Array.Clear(controlBuffer,0,clearCount); }
            }
            else
            {
                object collection=allKeys.GetValue(original,null);keys=(int)count.GetValue(collection,null);
                if(keys<=0 || keys>=256) throw new InvalidOperationException("Key control bound exceeded.");
                controls=keys+1;heldCount=0;
                try
                {
                    for(int i=0;i<keys;++i)
                    {
                        indexArgs[0]=i;
                        object control=item.GetValue(collection,indexArgs);
                        if(control==null) throw new InvalidOperationException("Key control is unavailable.");
                        int numeric=ValidateNumeric(ReadKeyCode(control));
                        if(numeric==imeNumeric) throw new InvalidOperationException("IME state is outside the key collection.");
                        if(seenCodes[numeric]) throw new InvalidOperationException("Duplicate key state bit.");
                        seenCodes[numeric]=true;
                        if(!down(control)) continue;
                        ++heldCount;if(numeric!=eNumeric) heldBuffer.Add(definedKeyValues[numeric]);
                    }
                }
                finally { indexArgs[0]=null; }
            }
            object ime=imeSelected(original);
            if(ime==null) throw new InvalidOperationException("IME state control is unavailable.");
            if(down(ime)) {++heldCount;heldBuffer.Add(imeCode);}
            return heldBuffer;
        }
        public EngineESnapshot Read()
        {
            var sample=new EngineESnapshot();if(unavailable.Length!=0 || original==null) return sample;
            sample.Added=added(original);if(!sample.Added) return sample;
            sample.Enabled=enabled(original);sample.OriginalIsCurrent=Object.ReferenceEquals(original,current());
            int controls,heldCount;List<object> other=HeldNonE(out controls,out heldCount);sample.ControlCount=controls;sample.OtherHeldCount=other.Count;
            object e=eKey(original);if(e==null) throw new InvalidOperationException("E control unavailable.");
            if(ReadKeyCode(e)!=eNumeric) throw new InvalidOperationException("Unexpected E state bit.");
            sample.Down=down(e);sample.Press=press(e);sample.Release=release(e);
            // Reject altered layouts that conceal a held control behind an E alias.
            if(heldCount>other.Count && !sample.Down) throw new InvalidOperationException("Unexpected E state alias.");
            return sample;
        }
        public int Queue(bool eDown)
        {
            if(original==null || !added(original)) throw new InvalidOperationException("Original keyboard removed.");
            int controls,heldCount;List<object> other=HeldNonE(out controls,out heldCount);
            if(eDown)
            {
                if(!enabled(original) || !Object.ReferenceEquals(original,current()) || heldCount!=0) throw new InvalidOperationException("Keyboard baseline changed before queue.");
                other.Add(eCode);
            }
            Array keys=Array.CreateInstance(keyType,other.Count);for(int i=0;i<other.Count;++i) keys.SetValue(other[i],i);
            if(invokeQueueState!=null)
            {
                invokeQueueState(original,keys);
                return eDown?0:other.Count;
            }
            try
            {
                oneArg[0]=keys;
                object state=stateConstructor.Invoke(oneArg);
                queueArgs[0]=original;queueArgs[1]=state;queueArgs[2]=-1.0;
                queue.Invoke(null,queueArgs);
            }
            finally { oneArg[0]=null;queueArgs[0]=null;queueArgs[1]=null;queueArgs[2]=null; }
            return eDown?0:other.Count;
        }
    }
}
