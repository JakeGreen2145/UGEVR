using System;

namespace Ugevr
{
    internal sealed class SessionCommand
    {
        public bool Enabled => false;
        public bool NeedsPose => false;
        public int Revision => 0;
        public string Recenter => null;
        public CameraOffset Camera => null;
    }
    internal sealed class InjectorSession
    {
        public ulong? CameraShortcutCount;
        public CameraOffset AppliedCamera { get; set; }
        public bool IsPendingRevision(int revision) => throw new NotSupportedException();
        public void ApplyTracking(SessionCommand command, ref double units, ref bool tilt) => throw new NotSupportedException();
        public void Acknowledge(SessionCommand command) => throw new NotSupportedException();
    }
}
