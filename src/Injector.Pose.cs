using Ugevr;

namespace Ugevr
{
    internal sealed partial class OpenXRBuiltInOwner
    {
        internal RigidPose ScheduledHead { get; private set; }

        // The injector reads this value only after the same Pump reports Submitted.
        partial void CapturePose(OpenXRStereo pair) { ScheduledHead = pair.Head; }
    }
}

public partial class Injector
{
    bool enablePoseHost;
    public OpenVrPoseHost PoseHost { get; private set; }

    void BindPoseHost()
    {
        enablePoseHost = Config.Bind("Extensions", "EnablePoseHost", false,
            "Allow an explicitly registered in-process client to read validated tracking poses. Loads no code.").Value;
    }

    void ClosePoseHost()
    {
        if (PoseHost == null) return;
        PoseHost.Close();
        PoseHost = null;
    }

    void StartOpenXRPoseHost()
    {
        if (enablePoseHost && !stopXR) PoseHost = new OpenVrPoseHost(true);
    }

    void PublishOpenXRPose()
    {
        var host = PoseHost;
        if (host == null) return;
        var id = openXR.LastScheduled;
        int code;
        int status = host.Publish(id.Generation, id.Number, openXR.ScheduledHead, out code);
        // A client can synchronously disable the injector. PumpOpenXR owns
        // deferred drain and must not touch another frame before it completes.
        if (status != 0)
            Logger.LogWarning("POSE_CLIENT_STOPPED generation=" + id.Generation + " frame=" + id.Number +
                " status=" + status + " client=" + code);
    }
}
