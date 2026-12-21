using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ugevr
{
    public sealed class PublicEngineEKeyboard : IEngineEKeyboard
    {
        static readonly MethodInfo BindStaticMethod=typeof(PublicEngineEKeyboard).GetMethod("BindStaticGeneric",BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindInstanceMethod=typeof(PublicEngineEKeyboard).GetMethod("BindInstanceGeneric",BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindBoolMethod=typeof(PublicEngineEKeyboard).GetMethod("BindBoolGeneric",BindingFlags.Static | BindingFlags.NonPublic);
        readonly string unavailable;
        readonly object original,eCode,imeCode;
        readonly int imeNumeric;
        readonly Type keyType;
        readonly HashSet<int> definedKeyCodes=new HashSet<int>();
        readonly HashSet<int> codesBuffer=new HashSet<int>();
        readonly List<object> heldBuffer=new List<object>();
        readonly object[] indexArgs=new object[1];
        readonly object[] oneArg=new object[1];
        readonly object[] queueArgs=new object[3];
        readonly Func<object> current;
        readonly Func<object,object> eKey,imeSelected;
        readonly Func<object,bool> enabled,added,down,press,release;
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
            imeNumeric=Convert.ToInt32(imeCode,System.Globalization.CultureInfo.InvariantCulture);
            foreach(object enumValue in Enum.GetValues(keyType))
                definedKeyCodes.Add(Convert.ToInt32(enumValue,System.Globalization.CultureInfo.InvariantCulture));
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
            original=current();
            unavailable=original==null?"keyboard_not_present":"";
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
            int numeric=Convert.ToInt32(value,System.Globalization.CultureInfo.InvariantCulture);
            if(imeNumeric<=0 || imeNumeric>=256 || numeric<=0 || numeric>imeNumeric || !definedKeyCodes.Contains(numeric)) throw new InvalidOperationException("Unexpected key state bit.");
            return numeric;
        }
        List<object> HeldNonE(out int controls,out int heldCount)
        {
            object collection=allKeys.GetValue(original,null);int keys=(int)count.GetValue(collection,null);
            if(keys<=0 || keys>=256) throw new InvalidOperationException("Key control bound exceeded.");
            controls=keys+1;heldCount=0;
            heldBuffer.Clear();codesBuffer.Clear();
            try
            {
                for(int i=0;i<keys;++i)
                {
                    indexArgs[0]=i;
                    object control=item.GetValue(collection,indexArgs);
                    if(control==null) throw new InvalidOperationException("Key control is unavailable.");
                    object value=code.GetValue(control,null);int numeric=ValidateCode(value);
                    if(numeric==imeNumeric) throw new InvalidOperationException("IME state is outside the key collection.");
                    if(!codesBuffer.Add(numeric)) throw new InvalidOperationException("Duplicate key state bit.");
                    if(!down(control)) continue;
                    ++heldCount;if(!value.Equals(eCode)) heldBuffer.Add(value);
                }
            }
            finally { indexArgs[0]=null; }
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
            if(!eCode.Equals(code.GetValue(e,null))) throw new InvalidOperationException("Unexpected E state bit.");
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
