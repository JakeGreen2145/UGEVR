using System;
using System.Globalization;
using UnityEngine;

namespace UGEVR.SteamInput.Fixture
{
    public sealed class SteamInputUnityRecipient : MonoBehaviour
    {
        internal bool Held { get; private set; }
        internal int ReleaseActions { get; private set; }
        internal int Receipts { get; private set; }
        internal int CompetingPresses { get; private set; }

        internal void Accept(SteamInputDigitalReceipt receipt)
        {
            switch (receipt.Event)
            {
                case SteamInputDigitalEvent.Admitted:
                    if (Held) throw new InvalidOperationException("Recipient admitted while held.");
                    break;
                case SteamInputDigitalEvent.Pressed:
                    if (Held) throw new InvalidOperationException("Recipient received an extra press.");
                    Held = true;
                    break;
                case SteamInputDigitalEvent.Released:
                    if (!Held) throw new InvalidOperationException("Recipient received a release without a press.");
                    Held = false;
                    ++ReleaseActions;
                    break;
                case SteamInputDigitalEvent.Cancelled:
                    Held = false;
                    break;
                default: throw new InvalidOperationException("Recipient received an empty receipt.");
            }
            ++Receipts;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "STEAM_INPUT_UNITY app={0} controller={1} set={2} action={3} name={4} generation={5} frame={6} event={7} loss={8} held={9} releases={10}",
                receipt.Action.AppId, receipt.Action.Controller, receipt.Action.ActionSet, receipt.Action.Action, receipt.Action.ActionName,
                receipt.Generation, receipt.Frame, receipt.Event, receipt.Loss, Held ? 1 : 0, ReleaseActions));
        }

        internal void AcceptCompetingPress()
        {
            if (Held || CompetingPresses != 0)
                throw new InvalidOperationException("Competing delivery overlapped the Steam Input route.");
            ++CompetingPresses;
            Debug.Log("STEAM_INPUT_UNITY competing-press steam-held=0");
        }
    }
}
