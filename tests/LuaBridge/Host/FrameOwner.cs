using Ugevr;

// Only the controlled test driver can construct and publish to the shipping host.
public sealed class FrameOwner
{
    public readonly OpenVrPoseHost Host = new OpenVrPoseHost();
    public int Code;

    public int Publish(ulong generation, ulong frame, double y)
    {
        var head = TrackingMath.FromOpenVr(new double[] {1,0,0,2, 0,1,0,y, 0,0,1,-3});
        return Host.Publish(generation, frame, head, out Code);
    }

    public void Close() { Host.Close(); }
}
