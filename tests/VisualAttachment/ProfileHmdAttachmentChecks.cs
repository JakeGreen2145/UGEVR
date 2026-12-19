using System;
using System.IO;
using System.Runtime.InteropServices;
using UGEVR.Pose;
using Ugevr;
using UnityEngine;

static class ProfileHmdAttachmentChecks
{
    sealed class Feed
    {
        readonly Abi.Read read;
        PoseDescriptor subscriber;
        HeadPose sample;
        internal int Starts, Stops;
        internal bool BusyStop;

        internal Feed()
        {
            read = delegate(Abi.Handle handle, ref HeadPose pose)
            {
                if (handle.Lease != 1 || handle.Generation != sample.Generation ||
                    pose.Version != Abi.Version) return PoseStatus.Invalid;
                pose = sample;
                return PoseStatus.Ok;
            };
        }

        internal PoseStatus Subscribe(Action<PoseBorrow> consume, out PoseClient client)
        {
            return PoseClient.Start(delegate(ref PoseDescriptor descriptor) {
                subscriber = descriptor;
                ++Starts;
                return PoseStatus.Ok;
            }, () => {
                if (BusyStop) return PoseStatus.Busy;
                subscriber = default;
                ++Stops;
                return PoseStatus.Ok;
            }, consume, out client);
        }

        internal void Send(ulong generation, ulong frame, float x = 2, float qy = 0, float qw = 1)
        {
            if (subscriber.OnPose == IntPtr.Zero) return;
            sample = new HeadPose { Generation = generation, Frame = frame, X = x, Y = 5, Z = 4, Qy = qy, Qw = qw };
            var api = new Abi.Api {
                Size = (uint)Marshal.SizeOf<Abi.Api>(), Version = Abi.Version,
                Capabilities = Abi.Head, Phase = Abi.Ready, Thread = Abi.Owner,
                Read = Marshal.GetFunctionPointerForDelegate(read)
            };
            var pointer = Marshal.AllocHGlobal((int)api.Size);
            try
            {
                Marshal.StructureToPtr(api, pointer, false);
                var callback = Marshal.GetDelegateForFunctionPointer<Abi.Callback>(subscriber.OnPose);
                Check(callback(subscriber.User, pointer, new Abi.Handle { Lease = 1, Generation = generation }) == 0,
                      "software pose consumer returned success");
            }
            finally { Marshal.FreeHGlobal(pointer); }
        }
    }

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    internal static void Run(string folder = null, string startup = null)
    {
        var context = folder == null ? null : File.ReadAllLines(Path.Combine(folder, "stored-context.txt"));
        string game = context?[2] ?? "steam:383870";
        string build = context?[3] ?? new string('a', 64);
        var cli = context == null ? null : new StoredAttachmentCli(context);
        var selector = new AuthoringSelector("Attachment", new[] { "Approved", "Marker" });
        string fallback = $"""
            schema_version: "1"
            game_id: "{game}"
            build_sha256: "{build}"
            scene_name: "Attachment"
            path_count: "2"
            path_0: "Approved"
            path_1: "Marker"
            component_type: ""
            kind: "visual_attachment_snapshot"
            selector_revision: "1"
            selector_sha256: "{build}"
            rule_revision: "1"
            calibration_revision: "1"
            source: "Hmd"
            offset_world: "0.5,0.25,0.125"
            rotation_xyzw: "0,0,0,1"
            """;
        string reviewed = cli == null ? fallback : cli.Resolve() ??
            throw new InvalidDataException("The disposable profile must resolve before the fixture starts.");
        string current = reviewed;
        bool removed = false;
        int reads = 0;
        string Resolve()
        {
            ++reads;
            return cli != null ? cli.Resolve() : removed ? null : current;
        }

        var profile = new HmdAttachmentProfile(game, build, selector, 1, 1, 1, reviewed, Resolve);
        if (startup != null)
        {
            CheckStartup(profile, Path.Combine(folder, "startup-settings.txt"), startup == "--profile-startup-relaunch");
            return;
        }
        if (folder == null)
        {
            CheckStartup(profile, null, false);
            reads = 0;
        }
        var feed = new Feed();
        var host = new ProfileHmdVisualAttachment();
        GameObject Root(int lifetime) => new("Approved") { scene = new("Attachment", lifetime) };
        GameObject Leaf(GameObject root)
        {
            var leaf = new GameObject("Marker", root) { scene = root.scene };
            leaf.Attached.Add(new MeshRenderer());
            return leaf;
        }
        var firstRoot = Root(1);
        var first = Leaf(firstRoot);
        var secondRoot = Root(2);
        var second = Leaf(secondRoot);
        var roots = new[] { firstRoot };
        var replacement = new[] { secondRoot };
        var baseline = (first.transform.localPosition, first.transform.localRotation, first.transform.hasChanged);
        void Restored(GameObject leaf)
        {
            var t = leaf.transform;
            Check((t.localPosition, t.localRotation, t.hasChanged) == baseline, "restore local pose and changed flag");
        }
        var anchor = new RigidPose(new Position(10, 20, 30), new Orientation(0, 1, 0, 1));
        var origin = new TrackingOrigin { Center = new Position(1, 2, 3), Initialized = true };
        Action forbidden = () => throw new InvalidOperationException("unexpected draw");
        bool Render(GameObject[] scope, ulong generation, ulong frame, Action draw, out AuthoringStatus status) =>
            host.TryRender(scope, generation, frame, anchor, origin, 2, true, draw, out status);
        AuthoringHandle Inspect(GameObject[] scope)
        {
            Check(host.InspectTarget(scope, out var offer) == AuthoringStatus.Unique, "inspect target");
            return offer;
        }
        void Confirm(GameObject[] scope, AuthoringHandle offer) =>
            Check(host.ConfirmTarget(scope, offer) == AuthoringStatus.Unique, "confirm exact inspected target");
        void Observe(GameObject leaf)
        {
            // Tracking delta (1,3,1) is doubled and yawed around +Y. The saved offset
            // is already in world units and rotates with the head about the same axis.
            var t = leaf.transform;
            Check(t.position == new Vector3(12.125f, 26.25f, 27.5f) &&
                  Math.Abs(t.rotation.y - Math.Sqrt(.5)) < 1e-6 &&
                  Math.Abs(t.rotation.w - Math.Sqrt(.5)) < 1e-6, "independent recenter, scale, axis and offset");
        }

        Check(host.InspectTarget(roots, out _) == AuthoringStatus.Disabled &&
              !Render(roots, 1, 1, forbidden, out _) && feed.Starts == 0 && reads == 0, "default off");
        try
        {
            var otherSource = new HmdAttachmentProfile(game, build, selector, 1, 1, 1,
                reviewed.Replace("\"Hmd\"", "\"RightGrip\""), Resolve);
            host.Enable(otherSource, feed.Subscribe);
            throw new InvalidOperationException("A grip rule cannot bind to the head-only feed");
        }
        catch (FormatException) { }
        Check(feed.Starts == 0 && reads == 0, "wrong source is refused before resolving or subscribing");
        Check(host.Enable(profile, feed.Subscribe) == PoseStatus.Ok && feed.Starts == 1, "explicit reviewed profile");
        var offer = Inspect(roots);
        feed.Send(1, 1);
        Check(!Render(roots, 1, 1, forbidden, out _), "offer alone is inert");
        Confirm(roots, offer);
        Check(!Render(roots, 1, 1, forbidden, out _), "preapproval pose cannot be reused");
        feed.Send(1, 2);
        Check(host.TryGetPendingFrame(out var pendingGeneration, out var pendingFrame) &&
              pendingGeneration == 1 && pendingFrame == 2 &&
              !Render(roots, 1, 1, forbidden, out _) &&
              Render(roots, pendingGeneration, pendingFrame, () => Observe(first), out _) &&
              !Render(roots, 1, 2, forbidden, out _) && !host.TryGetPendingFrame(out _, out _),
              "exact feed frame draws once");
        Restored(first);

        feed.Send(1, 3);
        Check(!Render(replacement, 1, 3, forbidden, out var status) && status == AuthoringStatus.Stale &&
              second.transform.Writes == 0, "scene replacement refuses old approval before writes");
        var newOffer = Inspect(replacement);
        Check(host.ConfirmTarget(replacement, offer) == AuthoringStatus.Stale, "old offer cannot follow replacement");
        Confirm(replacement, newOffer);
        feed.Send(1, 4);
        Check(Render(replacement, 1, 4, () => Observe(second), out _), "renewed target uses same live feed");
        Restored(second);

        feed.Send(2, 1);
        Check(!Render(replacement, 2, 1, forbidden, out _), "publisher generation ends live approval");
        Confirm(replacement, Inspect(replacement));
        feed.Send(2, 2);
        feed.BusyStop = true;
        Check(host.Disable() == PoseStatus.Busy, "stop can be deferred");
        feed.Send(2, 3);
        Check(!Render(replacement, 2, 3, forbidden, out _) &&
              host.Enable(profile, feed.Subscribe) == PoseStatus.Busy, "disabled while cleanup is pending");
        feed.BusyStop = false;
        Check(host.Disable() == PoseStatus.Ok && feed.Stops == 1 && Resolve() == reviewed, "disable preserves profile");
        Check(host.Enable(profile, feed.Subscribe) == PoseStatus.Ok && feed.Starts == 2, "explicit re-enable");
        feed.Send(3, 1);
        Check(!Render(replacement, 3, 1, forbidden, out _), "re-enable does not renew approval");
        Confirm(replacement, Inspect(replacement));
        var desired = new RigidPose(new Position(14, 27, 25), Orientation.Identity);
        HmdCalibrationPreview Preview(ulong frame)
        {
            var t = second.transform;
            int before = t.Writes;
            Check(host.PreviewCalibration(replacement, 3, frame, anchor, origin, 2, true, desired,
                out var preview) == AuthoringStatus.Unique && t.Writes == before, "preview without transform write");
            var p = preview.ProposedOffset.Position;
            Check(Math.Abs(p.X - 3) < 1e-6 && Math.Abs(p.Y - 1) < 1e-6 && Math.Abs(p.Z - 2) < 1e-6 &&
                  Math.Abs(preview.ProposedOffset.Rotation.Y + Math.Sqrt(.5)) < 1e-6 &&
                  preview.SavedOffset.Position.X == .5, "independent local offset and old value");
            return preview;
        }
        bool ForbiddenSave(HmdCalibrationPreview _) => throw new InvalidOperationException("unexpected save");
        feed.Send(3, 2);
        var preview = Preview(2);
        Check(host.CancelCalibration(preview) == AuthoringStatus.Complete &&
              host.ConfirmCalibration(replacement, preview, ForbiddenSave) == AuthoringStatus.Stale &&
              Resolve() == reviewed, "cancel invalidates the token and leaves the store untouched");

        preview = Preview(2);
        Check(host.ConfirmCalibration(roots, preview, ForbiddenSave) == AuthoringStatus.Stale &&
              Resolve() == reviewed, "scene replacement between preview and confirmation refuses persistence");
        Confirm(replacement, Inspect(replacement));
        Check(host.PreviewCalibration(replacement, 3, 2, anchor, origin, 2, true, desired, out _) ==
              AuthoringStatus.Stale, "renewal needs a post-approval sample");
        feed.Send(3, 3);
        preview = Preview(3);
        var renewed = Preview(3);
        Check(host.ConfirmCalibration(replacement, preview, ForbiddenSave) == AuthoringStatus.Stale,
              "latest preview is the only confirmable one");
        int saves = 0;
        Check(host.ConfirmCalibration(replacement, renewed, confirmed =>
        {
            ++saves;
            Check(confirmed == renewed && confirmed.Profile.RuleRevision == 1 &&
                  confirmed.Profile.CalibrationRevision == 1, "exact confirmed profile and pins");
            if (cli != null)
                cli.Run("save-calibration", "--source Hmd --rule-revision 1 --expected-revision 1" +
                    " --offset-world " + confirmed.OffsetWorld + " --rotation-xyzw " + confirmed.RotationXyzw);
            else
                current = reviewed.Replace("calibration_revision: \"1\"", "calibration_revision: \"2\"")
                    .Replace("0.5,0.25,0.125", confirmed.OffsetWorld)
                    .Replace("0,0,0,1", confirmed.RotationXyzw);
            return true;
        }) == AuthoringStatus.Complete && saves == 1 &&
              host.ConfirmCalibration(replacement, renewed, ForbiddenSave) == AuthoringStatus.Stale &&
              host.InspectTarget(replacement, out _) == AuthoringStatus.Disabled,
              "save executes once and retires the previous binding");
        Check(host.Disable() == PoseStatus.Ok && host.Enable(profile, feed.Subscribe) == PoseStatus.Stopped,
              "the original calibration revision cannot relaunch");
        string ResolveUpdated() => cli != null
            ? cli.Run("resolve", "--rule-revision 1 --calibration-revision 2")
            : removed ? null : current;
        var updated = new HmdAttachmentProfile(game, build, selector, 1, 1, 2, ResolveUpdated(), ResolveUpdated);
        host = new ProfileHmdVisualAttachment();
        Check(host.Enable(updated, feed.Subscribe) == PoseStatus.Ok, "new session reads saved offset");
        Confirm(replacement, Inspect(replacement));
        feed.Send(4, 1);
        void ObserveCalibration(Vector3 position)
        {
            var transform = second.transform;
            Check(Math.Abs(transform.position.x - position.x) < 1e-5 &&
                  Math.Abs(transform.position.y - position.y) < 1e-5 &&
                  Math.Abs(transform.position.z - position.z) < 1e-5 &&
                  Math.Abs(transform.rotation.y) < 1e-6 && Math.Abs(transform.rotation.w - 1) < 1e-6,
                  "reproduce authored alignment using saved local offset");
        }
        Check(Render(replacement, 4, 1, () => ObserveCalibration(new Vector3(14, 27, 25)), out _),
              "relaunch restores authored calibration");
        origin.RecenterPosition(new Position(2, 5, 4));
        feed.Send(4, 2);
        Check(Render(replacement, 4, 2, () => ObserveCalibration(new Vector3(12, 21, 27)), out _) &&
              ResolveUpdated() == updated.ReviewedSnapshot, "recenter composes the same saved offset in the new origin");
        Restored(second);

        if (cli != null) cli.Run("remove", "--expected-revision 1");
        removed = true;
        feed.Send(4, 3);
        int writes = second.transform.Writes;
        Check(!Render(replacement, 4, 3, forbidden, out status) && status == AuthoringStatus.Disabled &&
              second.transform.Writes == writes &&
              host.InspectTarget(replacement, out _) == AuthoringStatus.Disabled, "revocation retires binding");
        Check(host.Disable() == PoseStatus.Ok && feed.Stops == 3 &&
              host.Enable(updated, feed.Subscribe) == PoseStatus.Stopped && feed.Starts == 3,
              "revoked profile cannot resubscribe");
        Restored(second);
        Check(firstRoot.transform.Writes == 0 && secondRoot.transform.Writes == 0, "root untouched");
        Console.WriteLine(context == null ? "Profile HMD attachment ABI checks passed."
                                         : "Profile HMD attachment checks passed with a disposable controller store.");
    }

    static void CheckStartup(HmdAttachmentProfile profile, string settingsPath, bool relaunch)
    {
        var feed = new Feed();
        var host = new ProfileHmdVisualAttachment();
        var root = new GameObject("Approved") { scene = new("Attachment", 1) };
        var leaf = new GameObject("Marker", root) { scene = root.scene };
        leaf.Attached.Add(new MeshRenderer());
        var roots = new[] { root };
        var transform = leaf.transform;
        var baseline = (transform.localPosition, transform.localRotation, transform.hasChanged);
        var anchor = new RigidPose(default, Orientation.Identity);
        var origin = new TrackingOrigin { Initialized = true };
        string ReadBack(string text)
        {
            if (settingsPath == null) return text;
            File.WriteAllText(settingsPath, text);
            return File.ReadAllText(settingsPath);
        }

        var disabled = ProfileHmdVisualAttachment.EncodeStartupSettings(profile, false, .5);
        Check(host.EnableSavedStartup(profile, null, feed.Subscribe) == PoseStatus.Stopped &&
              host.EnableSavedStartup(profile, relaunch ? disabled : ReadBack(disabled), feed.Subscribe) == PoseStatus.Stopped &&
              host.EnableSavedStartup(profile, "invalid", feed.Subscribe) == PoseStatus.Invalid &&
              feed.Starts == 0, "absent, disabled and malformed preferences never subscribe");
        var saved = relaunch ? File.ReadAllText(settingsPath) :
            ReadBack(ProfileHmdVisualAttachment.EncodeStartupSettings(profile, true, .5));
        var otherSnapshot = new HmdAttachmentProfile(profile.GameId, profile.BuildSha256, profile.Selector,
            1, 2, 1, profile.ReviewedSnapshot.Replace("rule_revision: \"1\"", "rule_revision: \"2\""), profile.ResolveCurrent);
        Check(host.EnableSavedStartup(otherSnapshot, saved, feed.Subscribe) == PoseStatus.Stopped &&
              feed.Starts == 0, "saved enable is bound to the reviewed snapshot");
        Check(host.EnableSavedStartup(profile, saved, feed.Subscribe) == PoseStatus.Ok, "load enabled startup preference");
        feed.Send(1, 1);
        Check(!host.TryGetPendingFrame(out _, out _) && host.InspectTarget(roots, out var candidate) == AuthoringStatus.Unique &&
              host.ConfirmTarget(roots, candidate) == AuthoringStatus.Unique && !host.TryGetPendingFrame(out _, out _),
              "saved opt-in never grants target approval or admits an earlier pose");

        void Observe(float x, float z, double yaw)
        {
            var p = transform.position;
            var q = transform.rotation;
            Check(Math.Abs(p.x - x) < 1e-5 && Math.Abs(p.y - 5.25) < 1e-5 && Math.Abs(p.z - z) < 1e-5 &&
                  Math.Abs(q.y - Math.Sin(yaw / 2)) < 1e-5 && Math.Abs(q.w - Math.Cos(yaw / 2)) < 1e-5,
                  "independent startup smoothing position and orientation");
        }
        bool Render(ulong frame, Action draw) => host.TryRender(roots, 1, frame, anchor, origin, 1, true, draw, out _);
        feed.Send(1, 2);
        Check(Render(2, () => Observe(2.5f, 4.125f, 0)), "first approved frame uses raw pose");
        float quarter = (float)Math.Sqrt(.5);
        feed.Send(1, 3, 6, -quarter, -quarter);
        var rawPose = new RigidPose(new Position(6, 5, 4), Orientation.Yaw(Math.PI / 2));
        Check(host.PreviewCalibration(roots, 1, 3, anchor, origin, 1, true, rawPose, out var calibration) ==
              AuthoringStatus.Unique, "moving sample available for persistent calibration");
        var local = calibration.ProposedOffset;
        Check(Math.Abs(local.Position.X) < 1e-6 && Math.Abs(local.Position.Y) < 1e-6 &&
              Math.Abs(local.Position.Z) < 1e-6 && Math.Abs(local.Rotation.X) < 1e-6 &&
              Math.Abs(local.Rotation.Y) < 1e-6 && Math.Abs(local.Rotation.Z) < 1e-6 &&
              Math.Abs(Math.Abs(local.Rotation.W) - 1) < 1e-6 &&
              host.CancelCalibration(calibration) == AuthoringStatus.Complete,
              "persistent alignment uses raw tracking rather than transient draw lag");
        Check(Render(3, () =>
        {
            Observe(4 + .625f * quarter, 4 - .375f * quarter, Math.PI / 4);
            Check(host.Disable() == PoseStatus.Busy, "disable never interrupts borrowed pose");
        }), "second approved frame smooths along the short quaternion arc");
        Check((transform.localPosition, transform.localRotation, transform.hasChanged) == baseline &&
              host.Disable() == PoseStatus.Ok && feed.Stops == 1, "draw restored before releasing subscription");
        feed.Send(1, 4);
        Check(!Render(4, () => throw new InvalidOperationException("disabled startup drew")) &&
              (transform.localPosition, transform.localRotation, transform.hasChanged) == baseline &&
              root.transform.Writes == 0, "disable leaves no override or root writes");
        if (relaunch)
            Check(new ProfileHmdVisualAttachment().EnableSavedStartup(profile, ReadBack(disabled), feed.Subscribe) ==
                  PoseStatus.Stopped && feed.Starts == 1, "persisted disable stops the next host");
        Console.WriteLine(relaunch ? "Saved HMD authoring startup and smoothing relaunched in a fresh process."
                                   : "Saved HMD authoring startup and smoothing checks passed.");
    }
}
