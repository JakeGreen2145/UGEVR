namespace Ugevr
{
    // Keep held controls out of gameplay across close, cancellation, and owner replacement.
    internal struct RewiredPanelReservation
    {
        bool waitingForNeutral;

        internal bool Sample(bool wasOpen, bool open, bool reservedButton, bool neutral)
        {
            if (open || wasOpen || reservedButton) waitingForNeutral = true;
            if (!open && neutral) waitingForNeutral = false;
            return waitingForNeutral;
        }
    }

}
