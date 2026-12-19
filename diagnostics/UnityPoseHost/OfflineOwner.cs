using System;
using Ugevr;

// Test-only frame owner. The external registration example cannot access host internals.
public sealed class OfflineOwner : IDisposable
{
    public readonly OpenVrPoseHost Host = new OpenVrPoseHost();

    public int Frame(ulong frame)
    {
        var head = TrackingMath.FromOpenVr(new double[] {1,0,0,2, 0,1,0,1, 0,0,1,-3});
        int code;
        int status = Host.Publish(1, frame, head, out code);
        if (code != 0) throw new InvalidOperationException("Unexpected consumer failure " + code);
        return status;
    }

    public void Dispose() { Host.Close(); }
}
