namespace Ugevr
{
    // Mono heartbeat reporting only. Hosted players compile CameraLifetime.cs
    // without this partial so calibration does not change their pinned payloads.
    internal sealed partial class CameraLifetime
    {
        public long CurrentSelection { get { return Current!=null ? selection : 0; } }
    }
}
