using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Ugevr.Il2Cpp
{
    [Flags]
    public enum Il2CppRuntimeCapabilities : uint
    {
        None = 0u,
        Domain = 1u << 0,
        Assemblies = 1u << 1,
        Classes = 1u << 2,
        Fields = 1u << 3,
        StaticFields = 1u << 4,
        Methods = 1u << 5,
        Invoke = 1u << 6,
        Threads = 1u << 7,
        GcHandles = 1u << 8,
        WeakGcHandles = 1u << 9,
        Exceptions = 1u << 10,
        Strings = 1u << 11,
        SubclassQuery = 1u << 12,
        CachedPtrLiveness = 1u << 13,
    }

    public enum Il2CppRuntimeStatus : int
    {
        Ok = 0,
        InvalidArgument = 1,
        NotInitialized = 2,
        MissingExport = 3,
        MissingDomain = 4,
        NotFound = 5,
        NotUnityObject = 6,
        DestroyedObject = 7,
        ManagedException = 8,
        BufferTooSmall = 9,
        InvalidFieldOffset = 10,
        ReadFault = 11,
    }

    public enum Il2CppGcHandleKind : int
    {
        Strong = 0,
        Pinned = 1,
        Weak = 2,
    }

    public interface IIl2CppRuntimeBackend : IDisposable
    {
        Il2CppRuntimeCapabilities GetCapabilities();
        Il2CppRuntimeStatus ResolveCachedPtrOffset(out uint offset);
        Il2CppRuntimeStatus FindClass(string namespaceName, string className, string assemblyHint, bool strictAssemblyHint, out IntPtr klass);
        Il2CppRuntimeStatus FindField(IntPtr klass, string fieldName, bool walkParents, out IntPtr field);
        Il2CppRuntimeStatus FindMethod(IntPtr klass, string methodName, int argCount, bool walkParents, out IntPtr method);
        Il2CppRuntimeStatus TryReadCachedNativePtr(IntPtr il2CppObject, out IntPtr nativePtr);
        Il2CppRuntimeStatus ReadFieldBytes(IntPtr il2CppObject, IntPtr fieldInfo, byte[] buffer);
        Il2CppRuntimeStatus WriteFieldBytes(IntPtr il2CppObject, IntPtr fieldInfo, byte[] buffer);
        Il2CppRuntimeStatus InvokeNoArgs(IntPtr methodInfo, IntPtr instance, out IntPtr result, out string exceptionMessage);
        Il2CppRuntimeStatus CreateGcHandle(IntPtr il2CppObject, Il2CppGcHandleKind kind, out uint gcHandle);
        Il2CppRuntimeStatus GetGcHandleTarget(uint gcHandle, out IntPtr target);
        Il2CppRuntimeStatus FreeGcHandle(uint gcHandle);
    }

    public sealed class NativeIl2CppRuntimeBackend : IIl2CppRuntimeBackend
    {
        private const string DllName = "UgevrIl2CppRuntime.dll";
        [ThreadStatic]
        private static byte[] _exceptionBuffer;
        private IntPtr _handle;
        private bool _disposed;

        private NativeIl2CppRuntimeBackend(IntPtr handle)
        {
            _handle = handle;
        }

        public static bool TryCreate(IntPtr moduleHandle, out NativeIl2CppRuntimeBackend backend, out Il2CppRuntimeStatus status)
        {
            backend = null;
            IntPtr handle;
            int rawStatus = UgevrIl2CppRuntime_CreateForModule(moduleHandle, out handle);
            status = (Il2CppRuntimeStatus)rawStatus;
            if (status != Il2CppRuntimeStatus.Ok || handle == IntPtr.Zero)
            {
                return false;
            }
            backend = new NativeIl2CppRuntimeBackend(handle);
            return true;
        }

        public Il2CppRuntimeCapabilities GetCapabilities()
        {
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeCapabilities.None;
            return (Il2CppRuntimeCapabilities)UgevrIl2CppRuntime_GetCapabilities(_handle);
        }

        public Il2CppRuntimeStatus ResolveCachedPtrOffset(out uint offset)
        {
            offset = 0u;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_ResolveCachedPtrOffset(_handle, out offset);
        }

        public Il2CppRuntimeStatus FindClass(string namespaceName, string className, string assemblyHint, bool strictAssemblyHint, out IntPtr klass)
        {
            klass = IntPtr.Zero;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_FindClass(
                _handle,
                namespaceName ?? string.Empty,
                className,
                assemblyHint,
                strictAssemblyHint ? 1 : 0,
                out klass);
        }

        public Il2CppRuntimeStatus FindField(IntPtr klass, string fieldName, bool walkParents, out IntPtr field)
        {
            field = IntPtr.Zero;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_FindField(
                _handle,
                klass,
                fieldName,
                walkParents ? 1 : 0,
                out field);
        }

        public Il2CppRuntimeStatus FindMethod(IntPtr klass, string methodName, int argCount, bool walkParents, out IntPtr method)
        {
            method = IntPtr.Zero;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_FindMethod(
                _handle,
                klass,
                methodName,
                argCount,
                walkParents ? 1 : 0,
                out method);
        }

        public Il2CppRuntimeStatus TryReadCachedNativePtr(IntPtr il2CppObject, out IntPtr nativePtr)
        {
            nativePtr = IntPtr.Zero;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_TryReadCachedNativePtr(_handle, il2CppObject, out nativePtr);
        }

        public Il2CppRuntimeStatus ReadFieldBytes(IntPtr il2CppObject, IntPtr fieldInfo, byte[] buffer)
        {
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            if (buffer == null || buffer.Length == 0) return Il2CppRuntimeStatus.InvalidArgument;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_ReadFieldBytes(
                _handle,
                il2CppObject,
                fieldInfo,
                buffer,
                (uint)buffer.Length);
        }

        public Il2CppRuntimeStatus WriteFieldBytes(IntPtr il2CppObject, IntPtr fieldInfo, byte[] buffer)
        {
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            if (buffer == null || buffer.Length == 0) return Il2CppRuntimeStatus.InvalidArgument;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_WriteFieldBytes(
                _handle,
                il2CppObject,
                fieldInfo,
                buffer,
                (uint)buffer.Length);
        }

        public Il2CppRuntimeStatus InvokeNoArgs(IntPtr methodInfo, IntPtr instance, out IntPtr result, out string exceptionMessage)
        {
            result = IntPtr.Zero;
            exceptionMessage = null;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            var buffer = _exceptionBuffer;
            _exceptionBuffer = null;
            if (buffer == null) buffer = new byte[1024];
            try
            {
                var status = (Il2CppRuntimeStatus)UgevrIl2CppRuntime_InvokeNoArgs(
                    _handle,
                    methodInfo,
                    instance,
                    out result,
                    buffer,
                    buffer.Length);
                if (status == Il2CppRuntimeStatus.ManagedException)
                {
                    int nullIdx = Array.IndexOf(buffer, (byte)0);
                    int len = nullIdx >= 0 ? nullIdx : buffer.Length;
                    exceptionMessage = len > 0 ? Encoding.UTF8.GetString(buffer, 0, len) : "ManagedException";
                }
                return status;
            }
            finally
            {
                _exceptionBuffer = buffer;
            }
        }

        public Il2CppRuntimeStatus CreateGcHandle(IntPtr il2CppObject, Il2CppGcHandleKind kind, out uint gcHandle)
        {
            gcHandle = 0u;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_CreateGcHandle(_handle, il2CppObject, (int)kind, out gcHandle);
        }

        public Il2CppRuntimeStatus GetGcHandleTarget(uint gcHandle, out IntPtr target)
        {
            target = IntPtr.Zero;
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_GetGcHandleTarget(_handle, gcHandle, out target);
        }

        public Il2CppRuntimeStatus FreeGcHandle(uint gcHandle)
        {
            if (_disposed || _handle == IntPtr.Zero) return Il2CppRuntimeStatus.NotInitialized;
            return (Il2CppRuntimeStatus)UgevrIl2CppRuntime_FreeGcHandle(_handle, gcHandle);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != IntPtr.Zero)
            {
                UgevrIl2CppRuntime_Destroy(_handle);
                _handle = IntPtr.Zero;
            }
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_CreateForModule(IntPtr moduleHandle, out IntPtr outHandle);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern void UgevrIl2CppRuntime_Destroy(IntPtr handle);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern uint UgevrIl2CppRuntime_GetCapabilities(IntPtr handle);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_ResolveCachedPtrOffset(IntPtr handle, out uint outOffset);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Ansi)]
        private static extern int UgevrIl2CppRuntime_FindClass(
            IntPtr handle,
            string namespaceName,
            string className,
            string assemblyHint,
            int strictAssemblyHint,
            out IntPtr outClass);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Ansi)]
        private static extern int UgevrIl2CppRuntime_FindField(
            IntPtr handle,
            IntPtr klass,
            string fieldName,
            int walkParents,
            out IntPtr outField);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Ansi)]
        private static extern int UgevrIl2CppRuntime_FindMethod(
            IntPtr handle,
            IntPtr klass,
            string methodName,
            int argCount,
            int walkParents,
            out IntPtr outMethod);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_TryReadCachedNativePtr(
            IntPtr handle,
            IntPtr il2CppObject,
            out IntPtr outNativePtr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_ReadFieldBytes(
            IntPtr handle,
            IntPtr il2CppObject,
            IntPtr fieldInfo,
            [Out] byte[] outBuffer,
            uint bufferSize);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_WriteFieldBytes(
            IntPtr handle,
            IntPtr il2CppObject,
            IntPtr fieldInfo,
            [In] byte[] inBuffer,
            uint bufferSize);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_InvokeNoArgs(
            IntPtr handle,
            IntPtr methodInfo,
            IntPtr instance,
            out IntPtr outResult,
            [Out] byte[] exceptionBuffer,
            int exceptionBufferSize);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_CreateGcHandle(
            IntPtr handle,
            IntPtr il2CppObject,
            int kind,
            out uint outGcHandle);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_GetGcHandleTarget(
            IntPtr handle,
            uint gcHandle,
            out IntPtr outObject);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int UgevrIl2CppRuntime_FreeGcHandle(
            IntPtr handle,
            uint gcHandle);
    }

    public sealed class Il2CppGcHandleScope : IDisposable
    {
        private IIl2CppRuntimeBackend _backend;
        private uint _handle;

        internal Il2CppGcHandleScope(IIl2CppRuntimeBackend backend, uint handle)
        {
            _backend = backend;
            _handle = handle;
        }

        public uint Handle => _handle;
        public bool IsValid => _backend != null && _handle != 0u;

        public bool TryGetTarget(out IntPtr target, out Il2CppRuntimeStatus status)
        {
            target = IntPtr.Zero;
            if (!IsValid)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            status = _backend.GetGcHandleTarget(_handle, out target);
            return status == Il2CppRuntimeStatus.Ok && target != IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_backend != null && _handle != 0u)
            {
                _backend.FreeGcHandle(_handle);
            }
            _backend = null;
            _handle = 0u;
        }
    }

    public sealed class Il2CppRuntimeResolver : IDisposable
    {
        [ThreadStatic]
        private static byte[] _scratch4;
        [ThreadStatic]
        private static byte[] _scratchPtr;

        private IIl2CppRuntimeBackend _backend;
        private bool _ownsBackend;
        private bool _disposed;

        public Il2CppRuntimeResolver(IIl2CppRuntimeBackend backend, bool ownsBackend = true)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _ownsBackend = ownsBackend;
        }

        public bool IsDisposed => _disposed;

        public Il2CppRuntimeCapabilities Capabilities
        {
            get
            {
                if (_disposed || _backend == null) return Il2CppRuntimeCapabilities.None;
                return _backend.GetCapabilities();
            }
        }

        public bool HasCapability(Il2CppRuntimeCapabilities flag)
        {
            return (Capabilities & flag) == flag;
        }

        public bool TryResolveCachedPtrOffset(out uint offset, out Il2CppRuntimeStatus status)
        {
            offset = 0u;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            status = _backend.ResolveCachedPtrOffset(out offset);
            return status == Il2CppRuntimeStatus.Ok;
        }

        public bool TryReadCachedNativePtr(IntPtr il2CppObject, out IntPtr nativePtr, out Il2CppRuntimeStatus status)
        {
            nativePtr = IntPtr.Zero;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            status = _backend.TryReadCachedNativePtr(il2CppObject, out nativePtr);
            return status == Il2CppRuntimeStatus.Ok && nativePtr != IntPtr.Zero;
        }

        public bool IsUnityObjectAlive(IntPtr il2CppObject, out Il2CppRuntimeStatus status)
        {
            IntPtr nativePtr;
            return TryReadCachedNativePtr(il2CppObject, out nativePtr, out status);
        }

        public bool TryFindClass(
            string namespaceName,
            string className,
            out IntPtr klass,
            out Il2CppRuntimeStatus status,
            string assemblyHint = null,
            bool strictAssemblyHint = false)
        {
            klass = IntPtr.Zero;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (string.IsNullOrEmpty(className))
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            status = _backend.FindClass(namespaceName ?? string.Empty, className, assemblyHint, strictAssemblyHint, out klass);
            return status == Il2CppRuntimeStatus.Ok && klass != IntPtr.Zero;
        }

        public bool TryFindField(
            IntPtr klass,
            string fieldName,
            out IntPtr field,
            out Il2CppRuntimeStatus status,
            bool walkParents = true)
        {
            field = IntPtr.Zero;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (klass == IntPtr.Zero || string.IsNullOrEmpty(fieldName))
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            status = _backend.FindField(klass, fieldName, walkParents, out field);
            return status == Il2CppRuntimeStatus.Ok && field != IntPtr.Zero;
        }

        public bool TryFindMethod(
            IntPtr klass,
            string methodName,
            int argCount,
            out IntPtr method,
            out Il2CppRuntimeStatus status,
            bool walkParents = true)
        {
            method = IntPtr.Zero;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (klass == IntPtr.Zero || string.IsNullOrEmpty(methodName) || argCount < -1)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            status = _backend.FindMethod(klass, methodName, argCount, walkParents, out method);
            return status == Il2CppRuntimeStatus.Ok && method != IntPtr.Zero;
        }

        private static byte[] RentScratch4()
        {
            var buffer = _scratch4;
            _scratch4 = null;
            return buffer ?? new byte[4];
        }

        private static byte[] RentScratchPtr()
        {
            var buffer = _scratchPtr;
            _scratchPtr = null;
            return buffer ?? new byte[IntPtr.Size];
        }

        public bool TryReadInt32Field(IntPtr il2CppObject, IntPtr fieldInfo, out int value, out Il2CppRuntimeStatus status)
        {
            value = 0;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (il2CppObject == IntPtr.Zero || fieldInfo == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            var buffer = RentScratch4();
            try
            {
                status = _backend.ReadFieldBytes(il2CppObject, fieldInfo, buffer);
                if (status != Il2CppRuntimeStatus.Ok) return false;
                value = BitConverter.ToInt32(buffer, 0);
                return true;
            }
            finally
            {
                _scratch4 = buffer;
            }
        }

        public bool TryWriteInt32Field(IntPtr il2CppObject, IntPtr fieldInfo, int value, out Il2CppRuntimeStatus status)
        {
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (il2CppObject == IntPtr.Zero || fieldInfo == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            var buffer = RentScratch4();
            try
            {
                BitConverter.TryWriteBytes(buffer, value);
                status = _backend.WriteFieldBytes(il2CppObject, fieldInfo, buffer);
                return status == Il2CppRuntimeStatus.Ok;
            }
            finally
            {
                _scratch4 = buffer;
            }
        }

        public bool TryReadSingleField(IntPtr il2CppObject, IntPtr fieldInfo, out float value, out Il2CppRuntimeStatus status)
        {
            value = 0f;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (il2CppObject == IntPtr.Zero || fieldInfo == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            var buffer = RentScratch4();
            try
            {
                status = _backend.ReadFieldBytes(il2CppObject, fieldInfo, buffer);
                if (status != Il2CppRuntimeStatus.Ok) return false;
                value = BitConverter.ToSingle(buffer, 0);
                return true;
            }
            finally
            {
                _scratch4 = buffer;
            }
        }

        public bool TryWriteSingleField(IntPtr il2CppObject, IntPtr fieldInfo, float value, out Il2CppRuntimeStatus status)
        {
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (il2CppObject == IntPtr.Zero || fieldInfo == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            var buffer = RentScratch4();
            try
            {
                BitConverter.TryWriteBytes(buffer, value);
                status = _backend.WriteFieldBytes(il2CppObject, fieldInfo, buffer);
                return status == Il2CppRuntimeStatus.Ok;
            }
            finally
            {
                _scratch4 = buffer;
            }
        }

        public bool TryReadIntPtrField(IntPtr il2CppObject, IntPtr fieldInfo, out IntPtr value, out Il2CppRuntimeStatus status)
        {
            value = IntPtr.Zero;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (il2CppObject == IntPtr.Zero || fieldInfo == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            var buffer = RentScratchPtr();
            try
            {
                status = _backend.ReadFieldBytes(il2CppObject, fieldInfo, buffer);
                if (status != Il2CppRuntimeStatus.Ok) return false;
                value = IntPtr.Size == 8
                    ? new IntPtr(BitConverter.ToInt64(buffer, 0))
                    : new IntPtr(BitConverter.ToInt32(buffer, 0));
                return true;
            }
            finally
            {
                _scratchPtr = buffer;
            }
        }

        public bool TryInvokeNoArgs(
            IntPtr methodInfo,
            IntPtr instance,
            out IntPtr result,
            out string exceptionMessage,
            out Il2CppRuntimeStatus status)
        {
            result = IntPtr.Zero;
            exceptionMessage = null;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (methodInfo == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            status = _backend.InvokeNoArgs(methodInfo, instance, out result, out exceptionMessage);
            return status == Il2CppRuntimeStatus.Ok;
        }

        public bool TryRetainObject(
            IntPtr il2CppObject,
            Il2CppGcHandleKind kind,
            out Il2CppGcHandleScope scope,
            out Il2CppRuntimeStatus status)
        {
            scope = null;
            if (_disposed)
            {
                status = Il2CppRuntimeStatus.NotInitialized;
                return false;
            }
            if (il2CppObject == IntPtr.Zero)
            {
                status = Il2CppRuntimeStatus.InvalidArgument;
                return false;
            }
            uint handle;
            status = _backend.CreateGcHandle(il2CppObject, kind, out handle);
            if (status != Il2CppRuntimeStatus.Ok || handle == 0u)
            {
                return false;
            }
            scope = new Il2CppGcHandleScope(_backend, handle);
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsBackend && _backend != null)
            {
                _backend.Dispose();
            }
            _backend = null;
        }
    }
}
