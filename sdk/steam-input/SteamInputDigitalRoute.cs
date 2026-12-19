using System;
using System.Threading;

namespace UGEVR.SteamInput
{
    // Values recorded by the cooperating application from its own Steam Input binding.
    public struct SteamInputDigitalAction
    {
        public readonly uint AppId;
        public readonly ulong Controller, ActionSet, Action;
        public readonly string ActionName;

        public SteamInputDigitalAction(uint appId, ulong controller, ulong actionSet, ulong action, string actionName)
        {
            AppId = appId;
            Controller = controller;
            ActionSet = actionSet;
            Action = action;
            ActionName = actionName;
        }

        internal bool Valid
        {
            get {
                return AppId != 0 && Controller != 0 && ActionSet != 0 && Action != 0 &&
                    !string.IsNullOrEmpty(ActionName) && ActionName.IndexOf('\0') < 0;
            }
        }

        internal bool Matches(SteamInputDigitalAction other)
        {
            return AppId == other.AppId && Controller == other.Controller &&
                ActionSet == other.ActionSet && Action == other.Action &&
                string.Equals(ActionName, other.ActionName, StringComparison.Ordinal);
        }
    }

    public struct SteamInputDigitalFrame
    {
        public SteamInputDigitalAction Action;
        public ulong Generation, Number;
        public bool OwnsRecipient, Focused, Connected, Active, Pressed;
    }

    public enum SteamInputDigitalEvent { None, Admitted, Pressed, Released, Cancelled }
    public enum SteamInputDigitalLoss
    {
        None, Revoked, CompetingRoute, FocusLost, Disconnected, Inactive, IdentityChanged, InvalidFrame
    }

    public struct SteamInputDigitalReceipt
    {
        public readonly SteamInputDigitalAction Action;
        public readonly ulong Generation, Frame;
        public readonly SteamInputDigitalEvent Event;
        public readonly SteamInputDigitalLoss Loss;

        internal SteamInputDigitalReceipt(SteamInputDigitalAction action, ulong generation, ulong frame,
            SteamInputDigitalEvent change, SteamInputDigitalLoss loss)
        {
            Action = action;
            Generation = generation;
            Frame = frame;
            Event = change;
            Loss = loss;
        }
    }

    // Store one route per cooperating recipient. The application owns sampling,
    // source arbitration and synchronous consumption of every returned receipt.
    public sealed class SteamInputDigitalRoute
    {
        readonly object recipient;
        readonly Thread owner = Thread.CurrentThread;
        SteamInputDigitalAction selected;
        ulong generation, frame;
        int neutralFrames;
        bool pressed, admitted;

        public bool IsBound { get; private set; }
        public SteamInputDigitalLoss LastLoss { get; private set; }

        public SteamInputDigitalRoute(object recipient)
        {
            if (recipient == null) throw new ArgumentNullException("recipient");
            this.recipient = recipient;
        }

        bool IsOwner(object caller)
        {
            return Thread.CurrentThread == owner && ReferenceEquals(recipient, caller);
        }

        public bool TryBind(object caller, SteamInputDigitalAction action, ulong newGeneration)
        {
            if (!IsOwner(caller) || IsBound || !action.Valid || newGeneration <= generation) return false;
            selected = action;
            generation = newGeneration;
            frame = 0;
            neutralFrames = 0;
            admitted = pressed = false;
            LastLoss = SteamInputDigitalLoss.None;
            IsBound = true;
            return true;
        }

        // A false result carries no receipt. Inspect IsBound to distinguish a
        // normal hold/neutral frame from a terminal failure before admission.
        public bool TrySubmit(object caller, SteamInputDigitalFrame input, out SteamInputDigitalReceipt receipt)
        {
            receipt = default(SteamInputDigitalReceipt);
            if (!IsOwner(caller) || !IsBound || (input.Generation != 0 && input.Generation < generation)) return false;
            var loss = Check(input);
            if (loss != SteamInputDigitalLoss.None) return Close(loss, out receipt);
            if (input.Number == frame) return false; // Identical duplicate frame.
            frame = input.Number;
            bool changed = pressed != input.Pressed;
            pressed = input.Pressed;
            if (!admitted)
            {
                neutralFrames = input.Pressed ? 0 : neutralFrames + 1;
                if (neutralFrames < 3) return false;
                admitted = true;
                receipt = Receipt(SteamInputDigitalEvent.Admitted, SteamInputDigitalLoss.None);
                return true;
            }
            if (!changed) return false;
            receipt = Receipt(pressed ? SteamInputDigitalEvent.Pressed : SteamInputDigitalEvent.Released,
                SteamInputDigitalLoss.None);
            return true;
        }

        SteamInputDigitalLoss Check(SteamInputDigitalFrame input)
        {
            if (input.Generation != generation || !selected.Matches(input.Action)) return SteamInputDigitalLoss.IdentityChanged;
            if (!input.OwnsRecipient) return SteamInputDigitalLoss.CompetingRoute;
            if (!input.Focused) return SteamInputDigitalLoss.FocusLost;
            if (!input.Connected) return SteamInputDigitalLoss.Disconnected;
            if (!input.Active) return SteamInputDigitalLoss.Inactive;
            if (input.Number == 0 || input.Number < frame || (input.Number == frame && input.Pressed != pressed))
                return SteamInputDigitalLoss.InvalidFrame;
            return SteamInputDigitalLoss.None;
        }

        // Call on teardown or selected-route loss even if no more frames arrive.
        public bool TryRevoke(object caller, out SteamInputDigitalReceipt receipt)
        {
            receipt = default(SteamInputDigitalReceipt);
            return IsOwner(caller) && IsBound && Close(SteamInputDigitalLoss.Revoked, out receipt);
        }

        bool Close(SteamInputDigitalLoss loss, out SteamInputDigitalReceipt receipt)
        {
            IsBound = false;
            LastLoss = loss;
            receipt = admitted ? Receipt(SteamInputDigitalEvent.Cancelled, loss) : default(SteamInputDigitalReceipt);
            bool report = admitted;
            admitted = pressed = false;
            return report;
        }

        SteamInputDigitalReceipt Receipt(SteamInputDigitalEvent change, SteamInputDigitalLoss loss)
        {
            return new SteamInputDigitalReceipt(selected, generation, frame, change, loss);
        }
    }
}
