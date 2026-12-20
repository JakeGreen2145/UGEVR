using System;
using UnityEngine;

namespace UGEVR.SteamInput.Fixture
{
    // An explicitly wired scene fixture. It never looks up an app or device and
    // never samples any input system. Each update advances one scripted step.
    public sealed class SteamInputUnityProbe : MonoBehaviour
    {
        public SteamInputUnityRecipient Local, Peer;
        static readonly SteamInputDigitalAction FixtureAction = new SteamInputDigitalAction(771, 101, 301, 501, "local_interact");
        SteamInputDigitalRoute route;
        SteamInputUnityRecipient recipient, unselected;
        int step;
        bool started;
        internal bool Complete { get; private set; }

        void Start() { TryArm(Environment.GetCommandLineArgs()); }
        void Update()
        {
            try { Step(); }
            catch { Stop(); throw; }
        }
        void OnDisable() { Stop(); }

        internal bool TryArm(string[] args)
        {
            int optIns = 0;
            foreach (var arg in args)
                if (arg == "-ugevr-steam-input-unity") ++optIns;
            if (optIns == 0) return false;
            if (optIns != 1 || started || Local == null || Peer == null || ReferenceEquals(Local, Peer) ||
                !Local.isActiveAndEnabled || !Peer.isActiveAndEnabled || Local.Receipts != 0 || Peer.Receipts != 0)
                throw new InvalidOperationException("Expected one opt-in and two distinct fresh fixture recipients.");

            // Pin the selected scene components for the whole scenario.
            recipient = Local;
            unselected = Peer;
            route = new SteamInputDigitalRoute(recipient);
            Bind(1);
            started = true;
            return true;
        }

        void Bind(ulong generation)
        {
            if (!route.TryBind(recipient, FixtureAction, generation))
                throw new InvalidOperationException("Fixture action binding refused.");
        }

        static SteamInputDigitalFrame Frame(ulong generation, ulong frame, bool pressed = false,
            bool ownsRecipient = true, bool connected = true)
        {
            return new SteamInputDigitalFrame {
                Action = FixtureAction, Generation = generation, Number = frame,
                OwnsRecipient = ownsRecipient, Focused = true, Connected = connected, Active = true, Pressed = pressed
            };
        }

        void Submit(SteamInputDigitalFrame frame)
        {
            SteamInputDigitalReceipt receipt;
            if (route.TrySubmit(recipient, frame, out receipt)) recipient.Accept(receipt);
        }

        internal void Step()
        {
            if (route == null || Complete) return;
            if (recipient == null || unselected == null || !recipient.isActiveAndEnabled || !unselected.isActiveAndEnabled)
            {
                Stop();
                return;
            }
            switch (step++)
            {
                case 0: Submit(Frame(1, 1)); break;
                case 1: Submit(Frame(1, 2)); break;
                case 2: Submit(Frame(1, 3)); break;
                case 3: Submit(Frame(1, 4, true)); break;
                case 4: Submit(Frame(1, 4, true)); break;
                case 5: Submit(Frame(1, 5, true)); break;
                case 6:
                    SteamInputDigitalReceipt peerReceipt;
                    if (route.TrySubmit(unselected, Frame(1, 6), out peerReceipt))
                        throw new InvalidOperationException("Unselected peer obtained a receipt.");
                    break;
                case 7: Submit(Frame(1, 6)); break;
                case 8: Submit(Frame(1, 7, true)); break;
                case 9:
                    Submit(Frame(1, 8, ownsRecipient: false));
                    if (route.IsBound) throw new InvalidOperationException("Steam Input retained the selected route.");
                    recipient.AcceptCompetingPress();
                    break;
                case 10: Submit(Frame(1, 9, true)); break;
                case 11: Bind(2); break;
                case 12: Submit(Frame(1, 10, true)); break;
                case 13: Submit(Frame(2, 1, true)); break;
                case 14: Submit(Frame(2, 2)); break;
                case 15: Submit(Frame(2, 3)); break;
                case 16: Submit(Frame(2, 4)); break;
                case 17: Submit(Frame(2, 5, true)); break;
                case 18: Submit(Frame(2, 6, connected: false)); break;
                case 19:
                    if (route.IsBound || recipient.Held || recipient.Receipts != 8 ||
                        recipient.ReleaseActions != 1 || recipient.CompetingPresses != 1 ||
                        unselected.Receipts != 0 || unselected.CompetingPresses != 0)
                        throw new InvalidOperationException("Fixture recipient trace or cleanup was incomplete.");
                    Complete = true;
                    Debug.Log("STEAM_INPUT_UNITY passed local=8 peer=0 releases=1 competing-presses=1");
                    break;
            }
        }

        internal void Stop()
        {
            if (route == null) return;
            SteamInputDigitalReceipt receipt;
            bool cancelled = route.TryRevoke(recipient, out receipt);
            route = null;
            if (cancelled && recipient != null) recipient.Accept(receipt);
        }
    }
}
