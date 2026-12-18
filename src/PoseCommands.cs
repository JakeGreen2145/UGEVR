namespace Ugevr
{
    // Local shortcuts expire. Session edits stay attached to their revision
    // until a valid pose is available or a newer command replaces them.
    internal sealed class PoseCommands
    {
        double? requestedAt;
        bool keyboard;

        public void CancelShortcut() { requestedAt=null; }
        public bool HasShortcut { get { return requestedAt.HasValue; } }

        public void RequestShortcut(double now, bool fromKeyboard, bool eligible)
        {
            if (!eligible || (HasShortcut && keyboard && !fromKeyboard)) return;
            requestedAt=now;
            keyboard=fromKeyboard;
        }

        public bool ApplyShortcut(double now, bool eligible, TrackingOrigin origin, RigidPose head,
            out bool fromKeyboard)
        {
            fromKeyboard=keyboard;
            if (!HasShortcut) return false;
            double age=now-requestedAt.Value;
            CancelShortcut();
            if (!eligible || !(age>=0 && age<=.25)) return false;
            origin.Recenter("true",head);
            return true;
        }

        public static bool ApplySession(InjectorSession session, SessionCommand command, bool rendering,
            TrackingOrigin origin, RigidPose head, ref double units, ref bool tilt)
        {
            if (!rendering || command==null || !command.Enabled || !command.NeedsPose ||
                command.Revision<=session.AcknowledgedRevision) return false;
            if (command.Recenter!=null) origin.Recenter(command.Recenter,head);
            session.ApplyTracking(command,ref units,ref tilt);
            if (command.Camera!=null) session.AppliedCamera=origin.Offset=command.Camera;
            session.Acknowledge(command);
            return true;
        }
    }
}
