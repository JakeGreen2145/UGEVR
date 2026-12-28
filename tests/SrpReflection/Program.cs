using System;
using System.Reflection;
using Ugevr;

static class Program
{
    public static event Action<int, string> FakePipelineEvent;
    public static object CurrentPipeline { get; set; }

    enum FakeRenderType { Base = 0, Overlay = 1 }

    enum Wide : long { Zero }

    sealed class FakeCameraData
    {
        public bool HasCustomRender { get; set; }
        public FakeRenderType RenderType { get; set; }
        public System.Collections.Generic.List<object> CameraStack { get; set; }
        public int CopiedValue;
        public FakeRenderType Role = FakeRenderType.Overlay;
        public Wide Unsupported = Wide.Zero;
        public object SlotTarget;
        public FakeCameraData History = null;
        public readonly FakeCameraData LockedHistory = null;
        public void CopyTo(FakeCameraData other) { other.CopiedValue = CopiedValue; }
        public object GetSlot(int slot) { return slot == 7 ? SlotTarget : null; }
    }

    static FakeCameraData LookupCamera(string key, int pass) { return pass == 0 && key == "cam" ? lookupResult : null; }
    static FakeCameraData lookupResult;
    static int eventCalls;
    static void OnEvent(int a, string b) { eventCalls += a; }

    static int Main()
    {
        var ev = typeof(Program).GetEvent("FakePipelineEvent", BindingFlags.Static | BindingFlags.Public);
        Action<int, string> handler = OnEvent;
        Action add, remove;
        SrpReflection.BindStaticEvent(ev, handler, out add, out remove);

        var pipelineObj = new object();
        CurrentPipeline = pipelineObj;
        var stackList = new System.Collections.Generic.List<object>();
        var slotObj = new object();
        var data = new FakeCameraData { HasCustomRender = true, RenderType = FakeRenderType.Base, CameraStack = stackList, CopiedValue = 42, SlotTarget = slotObj };
        lookupResult = data;
        var dst = new FakeCameraData();
        var getPipeline = SrpReflection.BindStaticObjectGetter(typeof(Program).GetProperty("CurrentPipeline", BindingFlags.Static | BindingFlags.Public));
        var getCustom = SrpReflection.BindGetter<bool>(typeof(FakeCameraData), typeof(FakeCameraData).GetProperty("HasCustomRender"));
        var getStack = SrpReflection.BindObjectGetter(typeof(FakeCameraData), typeof(FakeCameraData).GetProperty("CameraStack"));
        var isBase = SrpReflection.BindEnumEquals(typeof(FakeCameraData), typeof(FakeCameraData).GetProperty("RenderType"), FakeRenderType.Base);
        var isOverlay = SrpReflection.BindEnumEquals(typeof(FakeCameraData), typeof(FakeCameraData).GetProperty("RenderType"), FakeRenderType.Overlay);
        var lookupCam = SrpReflection.BindStaticArgIntFunc<string>(typeof(Program).GetMethod("LookupCamera", BindingFlags.Static | BindingFlags.NonPublic));
        var getSlot = SrpReflection.BindInstanceIntFunc(typeof(FakeCameraData), typeof(FakeCameraData).GetMethod("GetSlot"));
        var copyTo = SrpReflection.BindSameTypeAction(typeof(FakeCameraData), typeof(FakeCameraData).GetMethod("CopyTo"));

        var history = typeof(FakeCameraData).GetField(nameof(FakeCameraData.History));
        var role = SrpReflection.TryBindIntOrEnumField(typeof(FakeCameraData).GetField("Role"));
        var copied = SrpReflection.TryBindIntOrEnumField(typeof(FakeCameraData).GetField("CopiedValue"));
        if (role(data) != 1 || copied(data) != 42 ||
            SrpReflection.TryBindIntOrEnumField(typeof(FakeCameraData).GetField("Unsupported")) != null)
            throw new InvalidOperationException("Camera setting field mismatch");
        data.Role = FakeRenderType.Base;
        var readHistory = SrpReflection.TryBindFieldGetter<object>(history);
        var writeHistory = SrpReflection.TryBindFieldSetter<object>(history);
        if (SrpReflection.TryBindFieldSetter<object>(typeof(FakeCameraData).GetField("LockedHistory")) != null ||
            SrpReflection.TryBindFieldSetter<object>(typeof(FakeCameraData).GetField("CopiedValue")) != null)
            throw new InvalidOperationException("Opaque writes must reject readonly and value fields");
        writeHistory(data, dst);
        try
        {
            writeHistory(data, slotObj);
            throw new InvalidOperationException("History accepted the wrong runtime type");
        }
        catch (InvalidCastException) { }
        if (data.History != dst) throw new InvalidOperationException("Rejected write changed history");

        // Warm up JIT + verify semantics
        add();
        FakePipelineEvent(3, "x");
        remove();
        if (eventCalls != 3 || FakePipelineEvent != null)
            throw new InvalidOperationException("Event binding mismatch");
        if (!ReferenceEquals(getPipeline(), pipelineObj))
            throw new InvalidOperationException("Static object getter mismatch");
        if (!getCustom(data))
            throw new InvalidOperationException("Getter binding mismatch");
        if (!ReferenceEquals(getStack(data), stackList))
            throw new InvalidOperationException("Object getter mismatch");
        if (!isBase(data) || isOverlay(data))
            throw new InvalidOperationException("Enum equals mismatch");
        if (!ReferenceEquals(lookupCam("cam", 0), data))
            throw new InvalidOperationException("Static arg int func mismatch");
        if (!ReferenceEquals(getSlot(data, 7), slotObj))
            throw new InvalidOperationException("Instance int func mismatch");
        copyTo(data, dst);
        if (dst.CopiedValue != 42)
            throw new InvalidOperationException("CopyTo binding mismatch");

        // Verify 0 B allocation across 1,000 hot-path calls for all bound delegates
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            if (!ReferenceEquals(getPipeline(), pipelineObj)) throw new InvalidOperationException("Unexpected pipeline");
            if (!getCustom(data)) throw new InvalidOperationException("Unexpected false");
            if (!ReferenceEquals(getStack(data), stackList)) throw new InvalidOperationException("Unexpected stack");
            if (role(data) != 0 || copied(data) != 42 || !isBase(data) || isOverlay(data)) throw new InvalidOperationException("Unexpected enum");
            if (!ReferenceEquals(lookupCam("cam", 0), data)) throw new InvalidOperationException("Unexpected lookup");
            if (!ReferenceEquals(getSlot(data, 7), slotObj)) throw new InvalidOperationException("Unexpected slot");
            writeHistory(data, dst);
            if (readHistory(data) != dst) throw new InvalidOperationException("History binding mismatch");
            copyTo(data, dst);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        if (allocAfter != allocBefore)
            throw new InvalidOperationException("Expected 0 B allocated, got " + (allocAfter - allocBefore));

        Console.WriteLine("SrpReflection tests passed (0 B hot-path allocations).");
        return 0;
    }
}
