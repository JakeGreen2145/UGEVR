using UnityEngine.EventSystems;

// Pre-existing game module. It never samples desktop input.
public sealed class SentinelModule : BaseInputModule
{
    public int Frames;
    public int PeerEdges { get; private set; }

    public void ReceivePeerEdge() { ++PeerEdges; }

    public override void Process() { Frames++; }
}
