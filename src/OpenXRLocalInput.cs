using System;
using UnityEngine;

namespace Ugevr
{
    // Added by a cooperating local player. No scene search, automatic pairing
    // or shared Input System device. A peer cannot bind through this component.
    [DisallowMultipleComponent]
    public sealed class OpenXRLocalInput : MonoBehaviour
    {
        OpenXRLocalDelivery.Binding binding;
        bool paused;

        public bool Bound { get { return binding != null && binding.Bound; } }

        public void Bind(Injector source, MonoBehaviour player)
        {
            var sink = player as IOpenXRLocalPlayer;
            if (Bound || source == null || player == null || sink == null || player.gameObject != gameObject)
                throw new InvalidOperationException("Expected one local player on this object");
            binding = source.BindLocalActions(sink, () => this != null && isActiveAndEnabled &&
                !paused && Application.isFocused && player != null && player.isActiveAndEnabled);
        }

        public void Unbind()
        {
            var previous = binding;
            if (previous != null) previous.Dispose();
            binding = null;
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
