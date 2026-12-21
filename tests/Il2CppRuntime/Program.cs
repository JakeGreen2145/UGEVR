using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Ugevr.Il2Cpp;

internal static class Program
{
    private sealed class FakeBackend : IIl2CppRuntimeBackend
    {
        public Il2CppRuntimeCapabilities Capabilities { get; set; } =
            Il2CppRuntimeCapabilities.Domain |
            Il2CppRuntimeCapabilities.Assemblies |
            Il2CppRuntimeCapabilities.Classes |
            Il2CppRuntimeCapabilities.Fields |
            Il2CppRuntimeCapabilities.Methods |
            Il2CppRuntimeCapabilities.Invoke |
            Il2CppRuntimeCapabilities.GcHandles |
            Il2CppRuntimeCapabilities.CachedPtrLiveness;

        public uint CachedPtrOffset { get; set; } = 0x10u;
        public bool Disposed { get; private set; }
        public int FreedGcHandles { get; private set; }
        public readonly Dictionary<IntPtr, IntPtr> NativePtrs = new Dictionary<IntPtr, IntPtr>();
        public readonly HashSet<IntPtr> NonUnityObjects = new HashSet<IntPtr>();
        public readonly Dictionary<IntPtr, byte[]> FieldStorage = new Dictionary<IntPtr, byte[]>();
        public Action<IntPtr> AfterReadField;
        private readonly Dictionary<uint, IntPtr> _gcHandles = new Dictionary<uint, IntPtr>();
        private uint _nextHandle = 1u;

        public Il2CppRuntimeCapabilities GetCapabilities() => Disposed ? Il2CppRuntimeCapabilities.None : Capabilities;

        public Il2CppRuntimeStatus ResolveCachedPtrOffset(out uint offset)
        {
            offset = CachedPtrOffset;
            return Il2CppRuntimeStatus.Ok;
        }

        public Il2CppRuntimeStatus FindClass(string namespaceName, string className, string assemblyHint, bool strictAssemblyHint, out IntPtr klass)
        {
            if (namespaceName == "UnityEngine" && className == "Camera")
            {
                if (strictAssemblyHint && assemblyHint != "UnityEngine.CoreModule")
                {
                    klass = IntPtr.Zero;
                    return Il2CppRuntimeStatus.NotFound;
                }
                klass = new IntPtr(0x1001);
                return Il2CppRuntimeStatus.Ok;
            }
            klass = IntPtr.Zero;
            return Il2CppRuntimeStatus.NotFound;
        }

        public Il2CppRuntimeStatus FindField(IntPtr klass, string fieldName, bool walkParents, out IntPtr field)
        {
            if (klass == new IntPtr(0x1001) && fieldName == "m_FieldOfView")
            {
                field = new IntPtr(0x2001);
                return Il2CppRuntimeStatus.Ok;
            }
            if (klass == new IntPtr(0x1001) && fieldName == "m_Depth")
            {
                field = new IntPtr(0x2002);
                return Il2CppRuntimeStatus.Ok;
            }
            if (klass == new IntPtr(0x1001) && fieldName == "m_CachedPtr" && walkParents)
            {
                field = new IntPtr(0x2003);
                return Il2CppRuntimeStatus.Ok;
            }
            field = IntPtr.Zero;
            return Il2CppRuntimeStatus.NotFound;
        }

        public Il2CppRuntimeStatus FindMethod(IntPtr klass, string methodName, int argCount, bool walkParents, out IntPtr method)
        {
            if (klass == new IntPtr(0x1001) && methodName == "get_main" && argCount == 0)
            {
                method = new IntPtr(0x3001);
                return Il2CppRuntimeStatus.Ok;
            }
            if (klass == new IntPtr(0x1001) && methodName == "ThrowSimulated" && argCount == 0)
            {
                method = new IntPtr(0x3002);
                return Il2CppRuntimeStatus.Ok;
            }
            method = IntPtr.Zero;
            return Il2CppRuntimeStatus.NotFound;
        }

        public Il2CppRuntimeStatus TryReadCachedNativePtr(IntPtr il2CppObject, out IntPtr nativePtr)
        {
            nativePtr = IntPtr.Zero;
            if (il2CppObject == IntPtr.Zero) return Il2CppRuntimeStatus.DestroyedObject;
            if (NonUnityObjects.Contains(il2CppObject)) return Il2CppRuntimeStatus.NotUnityObject;
            if (NativePtrs.TryGetValue(il2CppObject, out nativePtr) && nativePtr != IntPtr.Zero)
            {
                return Il2CppRuntimeStatus.Ok;
            }
            return Il2CppRuntimeStatus.DestroyedObject;
        }

        public Il2CppRuntimeStatus ReadFieldBytes(IntPtr il2CppObject, IntPtr fieldInfo, byte[] buffer)
        {
            if (!FieldStorage.TryGetValue(fieldInfo, out byte[] stored) || stored.Length != buffer.Length)
            {
                return Il2CppRuntimeStatus.NotFound;
            }
            Buffer.BlockCopy(stored, 0, buffer, 0, buffer.Length);
            AfterReadField?.Invoke(fieldInfo);
            return Il2CppRuntimeStatus.Ok;
        }

        public Il2CppRuntimeStatus WriteFieldBytes(IntPtr il2CppObject, IntPtr fieldInfo, byte[] buffer)
        {
            var copy = new byte[buffer.Length];
            Buffer.BlockCopy(buffer, 0, copy, 0, buffer.Length);
            FieldStorage[fieldInfo] = copy;
            return Il2CppRuntimeStatus.Ok;
        }

        public Il2CppRuntimeStatus InvokeNoArgs(IntPtr methodInfo, IntPtr instance, out IntPtr result, out string exceptionMessage)
        {
            result = IntPtr.Zero;
            exceptionMessage = null;
            if (methodInfo == new IntPtr(0x3001))
            {
                result = new IntPtr(0x4001);
                return Il2CppRuntimeStatus.Ok;
            }
            if (methodInfo == new IntPtr(0x3002))
            {
                exceptionMessage = "System.InvalidOperationException: simulated";
                return Il2CppRuntimeStatus.ManagedException;
            }
            return Il2CppRuntimeStatus.NotFound;
        }

        public Il2CppRuntimeStatus CreateGcHandle(IntPtr il2CppObject, Il2CppGcHandleKind kind, out uint gcHandle)
        {
            gcHandle = _nextHandle++;
            _gcHandles[gcHandle] = il2CppObject;
            return Il2CppRuntimeStatus.Ok;
        }

        public Il2CppRuntimeStatus GetGcHandleTarget(uint gcHandle, out IntPtr target)
        {
            if (!_gcHandles.TryGetValue(gcHandle, out target))
            {
                target = IntPtr.Zero;
            }
            return Il2CppRuntimeStatus.Ok;
        }

        public Il2CppRuntimeStatus FreeGcHandle(uint gcHandle)
        {
            if (_gcHandles.Remove(gcHandle))
            {
                FreedGcHandles++;
            }
            return Il2CppRuntimeStatus.Ok;
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Assertion failed: " + message);
        }
    }

    private static void RunManagedMockTests()
    {
        var fake = new FakeBackend();
        var liveCam = new IntPtr(0x4001);
        var deadCam = new IntPtr(0x4002);
        var plainObj = new IntPtr(0x4003);
        var nativeCam = new IntPtr(0x7001);

        fake.NativePtrs[liveCam] = nativeCam;
        fake.NativePtrs[deadCam] = IntPtr.Zero;
        fake.NonUnityObjects.Add(plainObj);

        using (var resolver = new Il2CppRuntimeResolver(fake))
        {
            Assert(resolver.HasCapability(Il2CppRuntimeCapabilities.CachedPtrLiveness), "Expected CachedPtrLiveness capability");
            Assert(resolver.TryResolveCachedPtrOffset(out uint offset, out var status) && status == Il2CppRuntimeStatus.Ok && offset == 0x10u,
                "Expected cached ptr offset 0x10");

            Assert(resolver.IsUnityObjectAlive(liveCam, out status) && status == Il2CppRuntimeStatus.Ok, "Live camera should be alive");
            Assert(resolver.TryReadCachedNativePtr(liveCam, out IntPtr ptr, out status) && ptr == nativeCam, "Expected exact native cam ptr");
            Assert(!resolver.IsUnityObjectAlive(deadCam, out status) && status == Il2CppRuntimeStatus.DestroyedObject, "Destroyed camera should report DestroyedObject");
            Assert(!resolver.IsUnityObjectAlive(plainObj, out status) && status == Il2CppRuntimeStatus.NotUnityObject, "Plain object should report NotUnityObject");

            Assert(resolver.TryFindClass("UnityEngine", "Camera", out IntPtr camClass, out status, "UnityEngine.CoreModule", true), "Expected Camera class");
            Assert(!resolver.TryFindClass("UnityEngine", "Camera", out _, out status, "Assembly-CSharp", true) && status == Il2CppRuntimeStatus.NotFound,
                "Strict mismatch should return NotFound");

            Assert(resolver.TryFindField(camClass, "m_FieldOfView", out IntPtr fovField, out status), "Expected fov field");
            Assert(resolver.TryWriteSingleField(liveCam, fovField, 88.5f, out status), "Write float field");
            Assert(resolver.TryReadSingleField(liveCam, fovField, out float fov, out status) && Math.Abs(fov - 88.5f) < 1e-4f, "Read float field");

            Assert(resolver.TryFindField(camClass, "m_Depth", out IntPtr depthField, out status), "Expected depth field");
            Assert(resolver.TryWriteInt32Field(liveCam, depthField, 12, out status), "Write int32 field");
            Assert(resolver.TryReadInt32Field(liveCam, depthField, out int depth, out status) && depth == 12, "Read int32 field");

            // Verify reentrant same-thread calls do not clobber outer call scratch buffers.
            Assert(resolver.TryFindField(camClass, "m_CachedPtr", out IntPtr cachedPtrField, out status), "Expected cachedPtr field");
            var otherPtrField = new IntPtr(0x2004);
            fake.FieldStorage[cachedPtrField] = IntPtr.Size == 8
                ? BitConverter.GetBytes(0x1122334455667788L)
                : BitConverter.GetBytes(0x11223344);
            fake.FieldStorage[otherPtrField] = IntPtr.Size == 8
                ? BitConverter.GetBytes(0x7766554433221100L)
                : BitConverter.GetBytes(0x77665544);

            bool reentrantRead4Ran = false;
            bool reentrantReadPtrRan = false;
            fake.AfterReadField = field =>
            {
                if (field == depthField)
                {
                    reentrantRead4Ran = true;
                    Assert(resolver.TryReadSingleField(liveCam, fovField, out float nestedFov, out var nestedStatus) &&
                           nestedStatus == Il2CppRuntimeStatus.Ok && Math.Abs(nestedFov - 88.5f) < 1e-4f,
                        "Reentrant float read failed");
                }
                else if (field == cachedPtrField)
                {
                    reentrantReadPtrRan = true;
                    Assert(resolver.TryReadIntPtrField(liveCam, otherPtrField, out IntPtr nestedPtr, out var nestedStatus) &&
                           nestedStatus == Il2CppRuntimeStatus.Ok &&
                           nestedPtr == (IntPtr.Size == 8 ? new IntPtr(0x7766554433221100L) : new IntPtr(0x77665544)),
                        "Reentrant IntPtr read failed");
                }
            };
            try
            {
                Assert(resolver.TryReadInt32Field(liveCam, depthField, out int outerDepth, out status) &&
                       status == Il2CppRuntimeStatus.Ok && outerDepth == 12,
                    "Outer int32 read was clobbered by reentrant call");
                Assert(reentrantRead4Ran, "Expected reentrant 4-byte scratch test to run");

                var expectedOuterPtr = IntPtr.Size == 8 ? new IntPtr(0x1122334455667788L) : new IntPtr(0x11223344);
                Assert(resolver.TryReadIntPtrField(liveCam, cachedPtrField, out IntPtr outerPtr, out status) &&
                       status == Il2CppRuntimeStatus.Ok && outerPtr == expectedOuterPtr,
                    "Outer IntPtr read was clobbered by reentrant call");
                Assert(reentrantReadPtrRan, "Expected reentrant IntPtr scratch test to run");
            }
            finally
            {
                fake.AfterReadField = null;
            }

            Assert(resolver.TryFindMethod(camClass, "get_main", 0, out IntPtr getMain, out status), "Expected get_main");
            Assert(resolver.TryInvokeNoArgs(getMain, IntPtr.Zero, out IntPtr invokedResult, out string exMsg, out status) &&
                   invokedResult == liveCam && exMsg == null, "Expected get_main invoke result");

            Assert(resolver.TryFindMethod(camClass, "ThrowSimulated", 0, out IntPtr throwMethod, out status), "Expected ThrowSimulated");
            Assert(!resolver.TryInvokeNoArgs(throwMethod, liveCam, out _, out exMsg, out status) &&
                   status == Il2CppRuntimeStatus.ManagedException &&
                   exMsg != null && exMsg.Contains("simulated"), "Expected formatted exception");

            using (var scope = RetainOrThrow(resolver, liveCam))
            {
                Assert(scope.IsValid, "GC handle scope should be valid");
                Assert(scope.TryGetTarget(out IntPtr target, out status) && target == liveCam, "GC handle target should match");
            }
            Assert(fake.FreedGcHandles == 1, "GC handle scope must free on dispose");
        }

        Assert(fake.Disposed, "Resolver disposal should dispose owned backend");
        Console.WriteLine("Managed mock Il2CppRuntimeResolver tests passed");
    }

    private static Il2CppGcHandleScope RetainOrThrow(Il2CppRuntimeResolver resolver, IntPtr obj)
    {
        Assert(resolver.TryRetainObject(obj, Il2CppGcHandleKind.Strong, out Il2CppGcHandleScope scope, out var status) &&
               status == Il2CppRuntimeStatus.Ok, "Expected GC handle creation");
        return scope;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr hLibModule);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoidFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr PtrFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IntFn();

    private static void RunNativePInvokeTests(string nativeDir)
    {
        Assert(SetDllDirectoryW(nativeDir), "SetDllDirectoryW failed");
        IntPtr mockMod = LoadLibraryW(Path.Combine(nativeDir, "MockIl2CppRuntimeFull.dll"));
        Assert(mockMod != IntPtr.Zero, "Failed to load MockIl2CppRuntimeFull.dll");

        try
        {
            var reset = Marshal.GetDelegateForFunctionPointer<VoidFn>(GetProcAddress(mockMod, "MockRuntime_Reset"));
            var getLiveCam = Marshal.GetDelegateForFunctionPointer<PtrFn>(GetProcAddress(mockMod, "MockRuntime_GetLiveCamera"));
            var getDeadCam = Marshal.GetDelegateForFunctionPointer<PtrFn>(GetProcAddress(mockMod, "MockRuntime_GetDestroyedCamera"));
            var getPlainObj = Marshal.GetDelegateForFunctionPointer<PtrFn>(GetProcAddress(mockMod, "MockRuntime_GetPlainObject"));
            var getSentinel = Marshal.GetDelegateForFunctionPointer<PtrFn>(GetProcAddress(mockMod, "MockRuntime_GetNativeCameraSentinel"));
            var getActiveHandles = Marshal.GetDelegateForFunctionPointer<IntFn>(GetProcAddress(mockMod, "MockRuntime_GetActiveGcHandleCount"));

            reset();

            Assert(NativeIl2CppRuntimeBackend.TryCreate(mockMod, out var backend, out var status) && status == Il2CppRuntimeStatus.Ok,
                "NativeIl2CppRuntimeBackend.TryCreate failed: " + status);

            using (var resolver = new Il2CppRuntimeResolver(backend))
            {
                Assert(resolver.HasCapability(Il2CppRuntimeCapabilities.CachedPtrLiveness), "Native CachedPtrLiveness missing");
                Assert(resolver.TryResolveCachedPtrOffset(out uint offset, out status) && offset == 0x10u, "Native offset mismatch");

                IntPtr liveCam = getLiveCam();
                IntPtr deadCam = getDeadCam();
                IntPtr plainObj = getPlainObj();
                IntPtr sentinel = getSentinel();

                Assert(resolver.TryReadCachedNativePtr(liveCam, out IntPtr nativePtr, out status) && nativePtr == sentinel,
                    "Native cached ptr mismatch");
                Assert(!resolver.IsUnityObjectAlive(deadCam, out status) && status == Il2CppRuntimeStatus.DestroyedObject,
                    "Native destroyed cam check failed");
                Assert(!resolver.IsUnityObjectAlive(plainObj, out status) && status == Il2CppRuntimeStatus.NotUnityObject,
                    "Native non-Unity object check failed");

                Assert(resolver.TryFindClass("UnityEngine", "Camera", out IntPtr camClass, out status, "UnityEngine.CoreModule"),
                    "Native FindClass Camera failed");
                Assert(resolver.TryFindField(camClass, "m_FieldOfView", out IntPtr fovField, out status),
                    "Native FindField m_FieldOfView failed");
                Assert(resolver.TryReadSingleField(liveCam, fovField, out float fov, out status) && Math.Abs(fov - 75.5f) < 1e-4f,
                    "Native initial fov mismatch");
                Assert(resolver.TryWriteSingleField(liveCam, fovField, 98.5f, out status), "Native write fov failed");
                Assert(resolver.TryReadSingleField(liveCam, fovField, out fov, out status) && Math.Abs(fov - 98.5f) < 1e-4f,
                    "Native updated fov mismatch");

                Assert(resolver.TryFindMethod(camClass, "ThrowSimulated", 0, out IntPtr throwMethod, out status),
                    "Native FindMethod ThrowSimulated failed");
                Assert(!resolver.TryInvokeNoArgs(throwMethod, liveCam, out _, out string exMsg, out status) &&
                       status == Il2CppRuntimeStatus.ManagedException &&
                       exMsg != null && exMsg.Contains("Camera stripped in build"),
                    "Native managed exception capture failed: " + exMsg);

                using (var gc = RetainOrThrow(resolver, liveCam))
                {
                    Assert(gc.TryGetTarget(out IntPtr target, out status) && target == liveCam, "Native GC target mismatch");
                    Assert(getActiveHandles() == 1, "Expected 1 active native GC handle");
                }
                Assert(getActiveHandles() == 0, "Expected 0 active native GC handles after Dispose");
            }
        }
        finally
        {
            FreeLibrary(mockMod);
        }

        Console.WriteLine("Live native P/Invoke Il2CppRuntimeResolver tests passed");
    }

    public static int Main(string[] args)
    {
        RunManagedMockTests();
        for (int i = 0; i + 1 < args.Length; ++i)
        {
            if (args[i] == "--native-dir")
            {
                RunNativePInvokeTests(args[i + 1]);
            }
        }
        return 0;
    }
}
