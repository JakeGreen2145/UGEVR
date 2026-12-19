using System;
using UnityEngine;

namespace Ugevr
{
    // The cooperating player supplies its own cached, normalized local state.
    // This getter must not update the input system, discover devices or poll hardware.
    public interface IOpenXRLocalGamepad
    {
        bool TryGetLocalGamepad(out LocalGamepadSample sample);
    }

    public struct LocalGamepadSample
    {
        public int DeviceId, UnityFrame;
        public ulong Sequence;
        public OwnedDualPadState State;
    }

    // Added by a cooperating local player. No scene search, automatic pairing
    // or shared Input System device. A peer cannot bind through this component.
    [DisallowMultipleComponent]
    public sealed class OpenXRLocalInput : MonoBehaviour
    {
        OpenXRLocalDelivery.Binding binding;
        Injector injector;
        bool paused, switching;

        public bool Bound { get { return binding != null && binding.Bound; } }

        public void MapButtons(MonoBehaviour player, params OpenXRLocalButtonMap[] maps)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapButtons(player as IOpenXRLocalPlayer, maps);
        }

        public void MapStickDeadzones(MonoBehaviour player, float move, float look)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapStickDeadzones(player as IOpenXRLocalPlayer, move, look);
        }

        public void MapPauseSelect(MonoBehaviour player)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapPauseSelect(player as IOpenXRLocalPlayer);
        }

        // Select once per binding before admission. No automatic fallback
        // when a pressure axis is absent or a source is replaced.
        public void MapConfirm(MonoBehaviour player, OpenXRLocalConfirmSource source)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapConfirm(player as IOpenXRLocalPlayer, source);
        }

        public void MapTriggerConfirm(MonoBehaviour player, double pressAt, double releaseBelow)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapTriggerConfirm(player as IOpenXRLocalPlayer, pressAt, releaseBelow);
        }

        public void MapDpad(MonoBehaviour player, OpenXRLocalStick stick, OpenXRLocalModifier modifier)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapDpad(player as IOpenXRLocalPlayer, stick, modifier);
        }

        public void MapVector(MonoBehaviour player, OpenXRLocalStick stick, OpenXRLocalModifier modifier,
                              OpenXRLocalDirection direction, OpenXRLocalVectorOutput output)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            binding.MapVector(player as IOpenXRLocalPlayer, stick, modifier, direction, output);
        }

        public OpenXRLocalFeedback RecordFeedback(MonoBehaviour player)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            return binding.RecordFeedback(player as IOpenXRLocalPlayer);
        }

        // For adapters with independently addressed motor commands. Never infer
        // the command's destination from whichever player is currently active.
        public OpenXRLocalFeedback RecordFeedback(MonoBehaviour player, OpenXRLocalSource source, int deviceId)
        {
            if (binding == null) throw new InvalidOperationException("No selected local player");
            return binding.RecordAddressedFeedback(player as IOpenXRLocalPlayer, source, deviceId);
        }

        public void Bind(Injector source, MonoBehaviour player)
        {
            var sink = player as IOpenXRLocalPlayer;
            if (Bound || switching || source == null || player == null || sink == null || player.gameObject != gameObject)
                throw new InvalidOperationException("Expected one local player on this object");
            binding = source.RequireLocalActionRoute().Bind(sink, () => this != null && isActiveAndEnabled &&
                !paused && Application.isFocused && player != null && player.isActiveAndEnabled &&
                source != null && source.HasLocalActionOwner());
            if (source.LocalMenuReleasedFrame == Time.frameCount) binding.LastUnityFrame = Time.frameCount;
            injector = source;
        }

        // Explicit subscription only. A source change ends the subscription.
        public IDisposable ObserveAccepted(MonoBehaviour player, Action<OpenXRLocalEvent> accepted, Action closed)
        {
            var current = binding;
            if (current == null || !ReferenceEquals(current.Player, player))
                throw new InvalidOperationException("Wrong local player");
            return current.Owner.Observe(current, accepted, closed);
        }

        public void SelectGamepad(MonoBehaviour player, int deviceId)
        {
            if (!(player is IOpenXRLocalGamepad) || deviceId <= 0)
                throw new InvalidOperationException("Expected a cooperating player and a positive device ID");
            Select(player, deviceId);
        }

        public void SelectOpenXR(MonoBehaviour player) { Select(player, 0); }

        // Opt in after the pump on each frame with an owned gamepad available.
        // Never read a second device to decide whether to switch.
        public bool TryHandBackToGamepad(MonoBehaviour player, int deviceId)
        {
            var current = binding;
            if (current == null || deviceId <= 0)
                throw new InvalidOperationException("Expected a bound player and a positive device ID");
            current.Owner.RequireSelection(current); // Check thread before reading Unity time.
            if (!current.CanHandBack(player as IOpenXRLocalPlayer, Time.frameCount)) return false;
            Select(player, deviceId);
            return true;
        }

        void Select(MonoBehaviour player, int deviceId)
        {
            var old = binding;
            if (old == null || !ReferenceEquals(old.Player, player))
                throw new InvalidOperationException("Wrong local player");
            old.Owner.RequireSelection(old);
            if (injector == null || old.DeviceId == deviceId)
                throw new InvalidOperationException("Missing owner or unchanged input source");
            var route = injector.RequireLocalActionRoute();
            var generation = injector.LocalMenuGeneration;
            switching = true;
            try {
                old.Dispose();
                // Cancellation may disable the receiver, unbind or stop the injector.
                if (binding != old || injector == null || injector.LocalMenuGeneration != generation ||
                    injector.RequireLocalActionRoute() != route)
                    throw new InvalidOperationException("Local ownership changed during handoff");
                binding = route.Bind(old.Player, old.Eligible);
                binding.DeviceId = deviceId;
                binding.LastUnityFrame = Time.frameCount;
            } finally { switching = false; }
        }

        public void Unbind()
        {
            var previous = binding;
            if (previous != null) previous.Dispose();
            if (binding == previous) {
                binding = null;
                injector = null;
            }
        }

        void OnDisable() { Unbind(); }
        void OnDestroy() { Unbind(); }
        void OnApplicationFocus(bool focused) { if (!focused) Unbind(); }
        void OnApplicationPause(bool value)
        {
            paused = value;
            if (value) Unbind();
        }
    }
}
