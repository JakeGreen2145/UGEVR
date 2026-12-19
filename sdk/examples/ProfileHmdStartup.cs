using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UGEVR.Pose;

namespace Ugevr
{
    public sealed partial class ProfileHmdVisualAttachment
    {
        const string StartupSchema = "ugevr-hmd-authoring-startup-v1";
        double smoothingRetention;
        RigidPose? previousDrawHead;

        // The trusted host persists this record in its own settings store.
        // Binding to the exact reviewed snapshot prevents an old preference
        // from activating a different selector, rule or calibration.
        public static string EncodeStartupSettings(HmdAttachmentProfile profile, bool enabled, double retention)
        {
            if (profile == null || String.IsNullOrEmpty(profile.ReviewedSnapshot))
                throw new ArgumentException("A reviewed profile is required.", "profile");
            if (!ValidRetention(retention)) throw new ArgumentOutOfRangeException("retention");
            return String.Join("\n", new[] { StartupSchema, SnapshotDigest(profile), enabled ? "on" : "off",
                retention.ToString("R", CultureInfo.InvariantCulture) });
        }

        public PoseStatus EnableSavedStartup(HmdAttachmentProfile profile, string saved, OpenVrPoseHost poseHost)
        {
            return EnableSavedStartup(profile, saved, delegate(Action<PoseBorrow> consume, out PoseClient client)
            {
                return global::OpenVrPoseRegistration.Attach(poseHost, consume, out client);
            });
        }

        public PoseStatus EnableSavedStartup(HmdAttachmentProfile profile, string saved, Subscribe subscribe)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (busy || client != null || attachment != null) return PoseStatus.Busy;
            if (String.IsNullOrEmpty(saved)) return PoseStatus.Stopped;
            if (saved.Length > 256 || profile == null || String.IsNullOrEmpty(profile.ReviewedSnapshot))
                return PoseStatus.Invalid;
            string[] fields = saved.Split('\n');
            double retention;
            if (fields.Length != 4 || fields[0] != StartupSchema ||
                (fields[2] != "on" && fields[2] != "off") ||
                !Double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out retention) ||
                !ValidRetention(retention)) return PoseStatus.Invalid;
            if (fields[1] != SnapshotDigest(profile) || fields[2] == "off") return PoseStatus.Stopped;
            var status = Enable(profile, subscribe);
            if (status == PoseStatus.Ok) smoothingRetention = retention;
            return status;
        }

        static string SnapshotDigest(HmdAttachmentProfile profile)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(profile.ReviewedSnapshot)))
                    .Replace("-", "");
        }

        static bool ValidRetention(double value) => !Double.IsNaN(value) && value >= 0 && value < 1;

        RigidPose SmoothHead(RigidPose current)
        {
            if (smoothingRetention == 0 || !previousDrawHead.HasValue) return current;
            var previous = previousDrawHead.Value;
            var a = previous.Rotation;
            var b = current.Rotation;
            double fresh = 1 - smoothingRetention;
            if (a.X*b.X + a.Y*b.Y + a.Z*b.Z + a.W*b.W < 0) fresh = -fresh;
            return new RigidPose(previous.Position * smoothingRetention + current.Position * (1 - smoothingRetention),
                new Orientation(a.X*smoothingRetention + b.X*fresh, a.Y*smoothingRetention + b.Y*fresh,
                    a.Z*smoothingRetention + b.Z*fresh, a.W*smoothingRetention + b.W*fresh));
        }
    }
}
