using System;
using System.Runtime.InteropServices;
using UnityEngine;

public sealed partial class V5PlayerProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct Identity { public ulong Generation, Number; public long Time; public ulong Revision, Epoch; }
    [DllImport(Dll)] static extern int ProbePredict(IntPtr first, IntPtr second, ulong revision, out Identity identity);
    [DllImport(Dll)] static extern int ProbeValidate(ref Identity identity, ulong revision);
    Identity prediction;

    // One creation per eye in this fixture. Never recreate or rebind either target.
    ulong Revision()
    {
        if (!left || !right || !left.IsCreated() || !right.IsCreated()) return 0;
        return ((ulong)(uint)left.GetInstanceID() << 32) | (uint)right.GetInstanceID();
    }

    partial void Predict(IntPtr first, IntPtr second)
    {
        if (ProbePredict(first, second, Revision(), out prediction) != 1)
            throw new InvalidOperationException("Scripted prediction refused");
    }

    partial void ReportPrediction(ref string report)
    {
        report += " managed=" + prediction.Generation + "," + prediction.Number + "," + prediction.Time +
                  "," + prediction.Revision + "," + prediction.Epoch;
    }

    partial void ValidatePrediction()
    {
        if (ProbeValidate(ref prediction, Revision()) != 1)
            throw new InvalidOperationException("Scripted identity changed");
    }
}
