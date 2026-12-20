using System;
using System.Globalization;
using UnityEngine;

// Only staged in the sleep player. Count actual Camera.Render callbacks
// independently of the host's submitted projection and pixel counters.
public sealed partial class OpenXRProbe
{
    readonly SleepEyeTrace sleepEyes = new SleepEyeTrace();

    partial void StartSleepEyes(ref bool attached)
    {
        Camera.onPreRender += BeforeSleepEye;
        Camera.onPostRender += AfterSleepEye;
        attached = true;
    }

    partial void StopSleepEyes()
    {
        Camera.onPreRender -= BeforeSleepEye;
        Camera.onPostRender -= AfterSleepEye;
    }

    void BeforeSleepEye(Camera camera) { RecordSleepEye(camera, true); }
    void AfterSleepEye(Camera camera) { RecordSleepEye(camera, false); }

    void RecordSleepEye(Camera camera, bool before)
    {
        if (camera.name != "UGEVR OpenXR eye") return;
        var target = camera.targetTexture;
        sleepEyes.Record(before, Time.frameCount, camera.GetInstanceID(),
            !camera.enabled && target ? target.GetInstanceID() : 0);
    }

    partial void CheckSleepEyes(ulong pair, ref string suffix)
    {
        var left = (RenderTexture)Field(owner, "left");
        var right = (RenderTexture)Field(owner, "right");
        if (!left || !right) throw new InvalidOperationException("Missing sleep eye targets");
        suffix = sleepEyes.Pair(pair, Time.frameCount, left.GetInstanceID(), right.GetInstanceID());
    }

    partial void FinishSleepEyes(ref string suffix)
    {
        suffix = sleepEyes.Drain();
    }
}

// Unity can swallow exceptions raised in camera callbacks. Retain the first
// mismatch until the next observed pair or final drain.
internal sealed class SleepEyeTrace
{
    int pairs, count, tick, previous, camera, first, second;
    bool invalid, drained;

    internal void Record(bool before, int unityFrame, int id, int target)
    {
        if (invalid) return;
        if (count == 0) { tick = unityFrame; first = target; }
        if (count == 2) second = target;
        if (camera == 0) camera = id;
        invalid = drained || pairs >= 8 || count >= 4 || before != (count % 2 == 0) ||
            id == 0 || camera != id || target == 0 || unityFrame != tick ||
            target != (count < 2 ? first : second);
        ++count;
    }

    internal string Pair(ulong number, int unityFrame, int left, int right)
    {
        if (invalid || drained || count != 4 || tick <= previous || tick != unityFrame ||
            number != (ulong)pairs + 1 || left == right || first != left || second != right ||
            (number == 6 && tick - previous < 6))
            throw new InvalidOperationException("Unexpected sleep eye callbacks or wake interval");
        previous = tick;
        count = 0;
        ++pairs;
        return String.Format(CultureInfo.InvariantCulture, " unity={0} left={1} right={2} eyes={3}",
            tick, left, right, pairs * 2);
    }

    internal string Drain()
    {
        if (invalid || drained || count != 0 || pairs != 8)
            throw new InvalidOperationException("Unexpected sleep eye drain");
        drained = true;
        return " eyes=16";
    }
}
