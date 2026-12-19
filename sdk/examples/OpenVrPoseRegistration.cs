using System;
using UGEVR.Pose;
using Ugevr;

// Compile into the explicitly selected consumer. Retain client and stop it on the owner.
public static class OpenVrPoseRegistration
{
    public static PoseStatus Attach(OpenVrPoseHost host, Action<PoseBorrow> consume, out PoseClient client)
    {
        client = null;
        if (host == null) return PoseStatus.Stopped;
        ulong ticket = 0;
        return PoseClient.Start(delegate(ref PoseDescriptor d)
        {
            return (PoseStatus)host.Start(new OpenVrPoseHost.Client {
                Size = d.Size, Version = d.Version, RequiredCapabilities = d.RequiredCapabilities,
                Phase = d.Phase, Thread = d.Thread, OnPose = d.OnPose, User = d.User
            }, out ticket);
        }, () => (PoseStatus)host.Stop(ticket), consume, out client);
    }
}
