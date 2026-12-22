using System;

public static class TestUrpCameraObservation
{
    sealed class Pipeline
    {
        internal readonly object Asset;
        internal Pipeline(object asset) { Asset = asset; }
    }

    public static void Run()
    {
        var asset = new object();
        var original = new Pipeline(asset);
        var replacement = new Pipeline(asset);
        if (!ReferenceEquals(original.Asset, replacement.Asset))
            throw new InvalidOperationException("Expected the replacement to retain the original asset");
        Check(70, original, 70, original, 71);
        Check(0, original, 70, replacement, 71);
        Check(71, replacement, 71, replacement, 71);
        Check(0, original, 70, original, 72);
        Check(0, null, 71, null, 71);
    }

    static void Check(int expected, Pipeline observed, int observedFrame, Pipeline current, int currentFrame)
    {
        if (UrpCameraObservation.Sample(observed, observedFrame, current, currentFrame) != expected)
            throw new InvalidOperationException("Wrong URP camera observation decision");
    }
}
