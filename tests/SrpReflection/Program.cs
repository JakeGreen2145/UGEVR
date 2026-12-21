using System;
using System.Reflection;
using Ugevr;

static class Program
{
    public static event Action<int, string> FakePipelineEvent;

    sealed class FakeCameraData
    {
        public bool HasCustomRender { get; set; }
        public int CopiedValue;
        public void CopyTo(FakeCameraData other) { other.CopiedValue = CopiedValue; }
    }

    static int eventCalls;
    static void OnEvent(int a, string b) { eventCalls += a; }

    static int Main()
    {
        var ev = typeof(Program).GetEvent("FakePipelineEvent", BindingFlags.Static | BindingFlags.Public);
        Action<int, string> handler = OnEvent;
        Action add, remove;
        SrpReflection.BindStaticEvent(ev, handler, out add, out remove);

        var data = new FakeCameraData { HasCustomRender = true, CopiedValue = 42 };
        var dst = new FakeCameraData();
        var getCustom = SrpReflection.BindGetter<bool>(typeof(FakeCameraData), typeof(FakeCameraData).GetProperty("HasCustomRender"));
        var copyTo = SrpReflection.BindSameTypeAction(typeof(FakeCameraData), typeof(FakeCameraData).GetMethod("CopyTo"));

        // Warm up JIT + verify semantics
        add();
        FakePipelineEvent(3, "x");
        remove();
        if (eventCalls != 3 || FakePipelineEvent != null)
            throw new InvalidOperationException("Event binding mismatch");
        if (!getCustom(data))
            throw new InvalidOperationException("Getter binding mismatch");
        copyTo(data, dst);
        if (dst.CopiedValue != 42)
            throw new InvalidOperationException("CopyTo binding mismatch");

        // Verify 0 B allocation across 1,000 hot-path calls for getter and CopyTo
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            if (!getCustom(data)) throw new InvalidOperationException("Unexpected false");
            copyTo(data, dst);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        if (allocAfter != allocBefore)
            throw new InvalidOperationException("Expected 0 B allocated, got " + (allocAfter - allocBefore));

        Console.WriteLine("SrpReflection tests passed (0 B hot-path allocations).");
        return 0;
    }
}
