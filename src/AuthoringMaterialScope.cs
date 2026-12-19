using System;
using UnityEngine;

namespace Ugevr
{
    // Borrows one material slot for a synchronous draw. The caller owns the replacement asset.
    public sealed class AuthoringMaterialScope
    {
        readonly AuthoringRendererBorrow borrow;
        readonly int slot;
        readonly Material replacement;
        readonly Material expectedOriginal;
        readonly int? expectedSlotCount;

        public AuthoringMaterialScope(AuthoringHandle selected, int slot, Material replacement,
            bool explicitlyEnabled = false)
        {
            if (slot < 0) throw new ArgumentOutOfRangeException("slot");
            this.slot = slot;
            this.replacement = replacement;
            borrow = new AuthoringRendererBorrow(selected, explicitlyEnabled);
        }

        // Bind the approval to the slot layout and material observed by the host.
        public AuthoringMaterialScope(AuthoringHandle selected, int slot, Material replacement,
            int expectedSlotCount, Material expectedOriginal, bool explicitlyEnabled = false)
            : this(selected, slot, replacement, explicitlyEnabled)
        {
            if (expectedSlotCount <= slot) throw new ArgumentOutOfRangeException("expectedSlotCount");
            this.expectedSlotCount = expectedSlotCount;
            this.expectedOriginal = expectedOriginal;
        }

        // Results other than Rendered mean no draw was invoked.
        public AuthoringRendererResult Render(AuthoringBrowser browser, GameObject[] approvedRoots,
            AuthoringHandle approvedRenderer, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            return borrow.Run(browser, approvedRoots, approvedRenderer, renderer => Draw(renderer, draw));
        }

        AuthoringRendererResult Draw(Renderer renderer, Action draw)
        {
            if (replacement == null) return AuthoringRendererResult.UnavailableMaterial;
            var slots = renderer.sharedMaterials;
            if (expectedSlotCount.HasValue &&
                (slots == null || slots.Length != expectedSlotCount.Value ||
                 IsDestroyed(expectedOriginal) || IsDestroyed(slots[slot]) || slots[slot] != expectedOriginal))
                return AuthoringRendererResult.StaleMaterialApproval;
            if (slots == null || slot >= slots.Length) return AuthoringRendererResult.InvalidSlot;
            int count = slots.Length;
            var original = slots[slot];
            if (IsDestroyed(original)) return AuthoringRendererResult.UnavailableMaterial;

            return AuthoringRendererBorrow.Draw(renderer, () => ReadSlots(renderer, count)[slot], value =>
            {
                if (IsDestroyed(value)) throw new InvalidOperationException("Material was destroyed.");
                // Unity returns a fresh array of shared references. Preserve any other slot changed by its owner.
                var current = ReadSlots(renderer, count);
                var expected = ReferenceEquals(value, replacement) ? original : replacement;
                if (current[slot] != expected)
                    throw new InvalidOperationException("Selected material slot changed before assignment.");
                current[slot] = value;
                renderer.sharedMaterials = current;
            }, original, replacement, draw);
        }

        static Material[] ReadSlots(Renderer renderer, int count)
        {
            var slots = renderer.sharedMaterials;
            if (slots == null || slots.Length != count)
                throw new InvalidOperationException("Selected renderer's material slot count changed.");
            return slots;
        }

        static bool IsDestroyed(Material material)
        {
            return material == null && !ReferenceEquals(material, null);
        }
    }
}
