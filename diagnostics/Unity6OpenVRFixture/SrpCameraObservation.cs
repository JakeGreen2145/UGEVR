internal static class SrpCameraObservation
{
    internal static int Sample(object observedInstance, int observedFrame, object currentInstance, int currentFrame)
    {
        if (observedInstance == null || !ReferenceEquals(observedInstance, currentInstance))
            return 0;
        return observedFrame >= currentFrame - 1 && observedFrame <= currentFrame ? observedFrame : 0;
    }
}
