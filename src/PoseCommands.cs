using System;
using System.Globalization;

namespace Ugevr
{
    // Local shortcuts expire. Session edits stay attached to their revision
    // until a valid pose is available or a newer command replaces them.
    internal sealed class PoseCommands
    {
        double? requestedAt;
        bool keyboard;
        // The pose owner outlives every selected Unity camera.
        public readonly TrackingOrigin Origin = new TrackingOrigin();
        internal ulong RecenterRevision { get; private set; }

        public void CancelShortcut() { requestedAt=null; }
        public bool HasShortcut { get { return requestedAt.HasValue; } }

        public void RequestShortcut(double now, bool fromKeyboard, bool eligible)
        {
            if (!eligible || (HasShortcut && keyboard && !fromKeyboard)) return;
            requestedAt=now;
            keyboard=fromKeyboard;
        }

        public bool ApplyShortcut(double now, bool eligible, RigidPose head,
            out bool fromKeyboard, InjectorSession session = null)
        {
            fromKeyboard=keyboard;
            if (!HasShortcut) return false;
            double age=now-requestedAt.Value;
            CancelShortcut();
            if (!eligible || !(age>=0 && age<=.25)) return false;
            Origin.Recenter("true",head);
            ++RecenterRevision;
            if (session!=null) RecordCalibration(session,"shortcut");
            return true;
        }

        public void InitializeCalibration(InjectorSession session, RigidPose head)
        {
            if (Origin.Initialized) return;
            Origin.Recenter("true",head);
            RecordCalibration(session,"initial");
        }

        public bool ApplySession(InjectorSession session, SessionCommand command, bool rendering,
            RigidPose head, ref double units, ref bool tilt)
        {
            if (!rendering || command==null || !command.Enabled || !command.NeedsPose ||
                !session.IsPendingRevision(command.Revision)) return false;
            InitializeCalibration(session,head);
            if (command.Recenter!=null)
            {
                Origin.Recenter(command.Recenter,head);
                ++RecenterRevision;
                RecordCalibration(session,"session",command);
            }
            session.ApplyTracking(command,ref units,ref tilt);
            if (command.Camera!=null) session.AppliedCamera=Origin.Offset=command.Camera;
            session.Acknowledge(command);
            return true;
        }

        void RecordCalibration(InjectorSession session, string source, SessionCommand command = null)
        {
            var center=Origin.Center;
            var forward=Origin.Yaw.Rotate(new Position(0,0,1));
            var horizon=Origin.Horizon;
            session.RecordCalibration(source,Number(center.X)+","+Number(center.Z),Number(center.Y),
                Number(Math.Atan2(forward.X,forward.Z)*180/Math.PI),
                Number(horizon.X)+","+Number(horizon.Y)+","+Number(horizon.Z)+","+Number(horizon.W),command);
        }

        static string Number(double value) { return value.ToString("R",CultureInfo.InvariantCulture); }
    }
}
