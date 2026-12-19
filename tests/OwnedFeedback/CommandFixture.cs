using System.Runtime.InteropServices;
using UnityEngine.InputSystem.LowLevel;

namespace UnityEngine.InputSystem.Utilities { public struct FourCC { public int Code; } }
namespace UnityEngine.InputSystem.LowLevel
{
    [StructLayout(LayoutKind.Explicit,Size=8)]
    public struct InputDeviceCommand
    {
        [FieldOffset(0)] public Utilities.FourCC type;
        [FieldOffset(4)] public int sizeInBytes;
    }
    public unsafe delegate long? InputDeviceCommandDelegate(InputDevice device,InputDeviceCommand* command);
    [StructLayout(LayoutKind.Explicit,Size=16)]
    internal struct DualMotorRumbleCommand
    {
        [FieldOffset(0)] public InputDeviceCommand header;
        [FieldOffset(8)] public float low;
        [FieldOffset(12)] public float high;
    }
}
namespace UnityEngine.InputSystem
{
    public partial class InputDevice { public int deviceId {get;set;}=37; }
    public static partial class InputSystem
    {
        public static event InputDeviceCommandDelegate onDeviceCommand;
        public static int Listeners => onDeviceCommand?.GetInvocationList().Length ?? 0;
        public static unsafe long? Send(InputDevice device,float low,float high,int size=16,string tag="RMBL")
        {
            var command=new DualMotorRumbleCommand {low=low,high=high};
            command.header.sizeInBytes=size;
            foreach(char c in tag) command.header.type.Code=(command.header.type.Code<<8)|c;
            if(onDeviceCommand!=null)
                foreach(InputDeviceCommandDelegate callback in onDeviceCommand.GetInvocationList())
                {
                    var result=callback(device,&command.header);
                    if(result.HasValue) return result;
                }
            return null;
        }
    }
}
