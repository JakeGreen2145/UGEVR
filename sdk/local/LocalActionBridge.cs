// Compile into the cooperating adapter with references to the local input
// component and UGEVR.Actions. No discovery or native library imports.
using System;
using System.Threading;
using Ugevr;
using UnityEngine;

namespace UGEVR.Actions
{
    public sealed class LocalActionBridge
    {
        public delegate ActionStatus PublishHost(ref ActionSnapshot snapshot);

        readonly Thread owner = Thread.CurrentThread;
        readonly ActionOrigin origin;
        readonly PublishHost publish;
        ActionClient client;
        IDisposable observation;
        ActionSnapshot cancellation;
        bool sending;

        public ActionStatus Status { get; private set; }
        public bool Closed { get { return observation == null; } }

        LocalActionBridge(ActionOrigin origin, PublishHost publish)
        {
            this.origin = origin;
            this.publish = publish;
        }

        public static ActionStatus Start(OpenXRLocalInput input, MonoBehaviour player, ActionOrigin origin,
                                         ActionClient.StartHost start, ActionClient.StopHost stop,
                                         PublishHost publish, Action<ActionBorrow> consume,
                                         out LocalActionBridge bridge)
        {
            bridge = null;
            if (ReferenceEquals(input, null) || ReferenceEquals(player, null) || publish == null ||
                start == null || stop == null || consume == null || origin.Binding == 0)
                return ActionStatus.Invalid;
            if (origin.Source != ActionSource.OpenXR ||
                (origin.Profile != ActionProfile.Touch && origin.Profile != ActionProfile.Index))
                return ActionStatus.Unsupported;

            var pending = new LocalActionBridge(origin, publish);
            pending.observation = input.ObserveAccepted(player, pending.Accepted, pending.Close);
            try {
                var result = ActionClient.Start(start, stop, origin, consume, out pending.client);
                if (result != ActionStatus.Ok) return result;
                bridge = pending;
                if (!pending.Closed) return ActionStatus.Ok;
                pending.Stop();
                return ActionStatus.Expired;
            } finally {
                if (bridge == null && !pending.Closed) pending.observation.Dispose();
            }
        }

        ActionStatus Send(ActionSnapshot snapshot)
        {
            sending = true;
            try { return publish(ref snapshot); }
            catch { return ActionStatus.CallbackFailed; }
            finally { sending = false; }
        }

        void Accepted(OpenXRLocalEvent input)
        {
            if (client == null || input.Source != OpenXRLocalSource.OpenXR ||
                input.DeviceId != 0 || input.GamepadSequence != 0 ||
                input.Profile != (origin.Profile == ActionProfile.Touch ? 1u : 2u)) {
                Status = ActionStatus.Unsupported;
                observation.Dispose();
                return;
            }

            var value = ActionSnapshot.Create(origin);
            value.Generation = input.Generation;
            value.Frame = input.Frame;
            value.Epoch = input.Epoch;
            value.DisplayTime = input.DisplayTime;
            var neutral = value;
            neutral.Event = ActionEvent.Cancelled;
            value.Event = input.Phase == OpenXRLocalPhase.Admitted ? ActionEvent.Admitted : ActionEvent.Sample;
            value.MoveX = input.MoveX;
            value.MoveY = input.MoveY;
            value.LookX = input.LookX;
            value.LookY = input.LookY;
            value.Trigger = input.Trigger;
            if (input.West) value.Buttons |= ActionButtons.West;
            if (input.South) value.Buttons |= ActionButtons.South;
            if (input.East) value.Buttons |= ActionButtons.East;
            if (input.Start) value.Buttons |= ActionButtons.Start;

            Status = Send(value);
            if (Status == ActionStatus.Ok) cancellation = neutral;
            else observation.Dispose();
        }

        // Cancellation identifies the last successful mirror delivery. The
        // player's last offered event can instead be a refused or stale sample.
        void Close()
        {
            observation = null;
            if (cancellation.Event == ActionEvent.Cancelled) {
                var last = cancellation;
                cancellation = default(ActionSnapshot);
                var result = Send(last);
                if (Status == ActionStatus.Ok) Status = result;
            }
            Release();
        }

        ActionStatus Release()
        {
            if (client == null) return ActionStatus.Ok;
            ActionStatus result;
            try { result = client.Stop(); }
            catch { result = ActionStatus.CallbackFailed; }
            if (result == ActionStatus.Ok) client = null;
            else Status = result;
            return result;
        }

        // A refused host stop leaves the managed registration rooted for retry.
        public ActionStatus Stop()
        {
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (sending) return ActionStatus.Busy;
            if (Closed) return Release();
            observation.Dispose();
            return client == null ? ActionStatus.Ok : Status;
        }
    }
}
