using System;
using UnityEngine;

namespace Ugevr
{
    public sealed class AuthoringMaterialBinding
    {
        internal readonly AuthoringHandle Renderer;
        internal readonly int Slot, ExpectedSlotCount;
        internal readonly Material Replacement, ExpectedOriginal;

        public AuthoringMaterialBinding(AuthoringHandle renderer, int slot, Material replacement,
            int expectedSlotCount, Material expectedOriginal)
        {
            if (renderer == null) throw new ArgumentNullException("renderer");
            if (slot < 0) throw new ArgumentOutOfRangeException("slot");
            if (expectedSlotCount <= slot) throw new ArgumentOutOfRangeException("expectedSlotCount");
            Renderer = renderer;
            Slot = slot;
            ExpectedSlotCount = expectedSlotCount;
            Replacement = replacement;
            ExpectedOriginal = expectedOriginal;
        }
    }

    // Explicitly scoped to one approved slot on each selected renderer.
    public sealed class AuthoringMaterialSetScope
    {
        public const int MaxRenderers = 16;
        readonly AuthoringMaterialScope[] selected;
        readonly bool enabled;

        public AuthoringMaterialSetScope(AuthoringMaterialBinding[] selected, bool explicitlyEnabled = false)
        {
            if (selected == null || selected.Length == 0 || selected.Length > MaxRenderers)
                throw new ArgumentException("Select between one and sixteen renderer bindings.", "selected");
            this.selected = new AuthoringMaterialScope[selected.Length];
            for (int i = 0; i < selected.Length; i++)
            {
                var binding = selected[i];
                if (binding == null) throw new ArgumentException("Every renderer requires an explicit binding.", "selected");
                this.selected[i] = new AuthoringMaterialScope(binding.Renderer, binding.Slot, binding.Replacement,
                    binding.ExpectedSlotCount, binding.ExpectedOriginal, explicitlyEnabled);
            }
            enabled = explicitlyEnabled;
        }

        public AuthoringRendererResult Render(AuthoringBrowser browser, GameObject[] approvedRoots,
            AuthoringHandle[] approvedRenderers, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            if (!enabled) return AuthoringRendererResult.Disabled;
            if (approvedRenderers == null || approvedRenderers.Length != selected.Length)
                return AuthoringRendererResult.InvalidSelection;
            var approval = (AuthoringHandle[])approvedRenderers.Clone();
            return new Operation(selected, browser, approvedRoots, approval, draw).Borrow(0);
        }

        sealed class Operation
        {
            readonly AuthoringMaterialScope[] selected;
            readonly AuthoringBrowser browser;
            readonly GameObject[] roots;
            readonly AuthoringHandle[] approval;
            readonly Action draw;
            readonly Renderer[] renderers;
            readonly Material[] originals;
            readonly int[] counts;

            internal Operation(AuthoringMaterialScope[] selected, AuthoringBrowser browser,
                GameObject[] roots, AuthoringHandle[] approval, Action draw)
            {
                this.selected = selected;
                this.browser = browser;
                this.roots = roots;
                this.approval = approval;
                this.draw = draw;
                renderers = new Renderer[selected.Length];
                originals = new Material[selected.Length];
                counts = new int[selected.Length];
            }

            // Acquire every existing renderer lease before reading or writing any slot.
            internal AuthoringRendererResult Borrow(int index)
            {
                if (index == selected.Length) return PrepareAndDraw();
                return selected[index].Borrow(browser, roots, approval[index], renderer =>
                {
                    renderers[index] = renderer;
                    return Borrow(index + 1);
                });
            }

            AuthoringRendererResult PrepareAndDraw()
            {
                for (int i = 0; i < selected.Length; i++)
                {
                    var status = selected[i].Prepare(renderers[i], out originals[i], out counts[i]);
                    if (status != AuthoringRendererResult.Rendered) return status;
                }
                return DrawAt(0);
            }

            // Each existing slot scope restores in reverse order even if another slot
            // or the draw fails. Each scope preserves foreign changes to its renderer.
            AuthoringRendererResult DrawAt(int index)
            {
                if (index == selected.Length)
                {
                    for (int i = 0; i < selected.Length; i++)
                    {
                        GameObject owner;
                        if (browser.Validate(roots, approval[i]) != AuthoringStatus.Unique ||
                            browser.ValidateComponentOwner(roots, approval[i], renderers[i], out owner) !=
                                AuthoringStatus.Unique)
                            return AuthoringRendererResult.InvalidSelection;
                        if (!selected[i].HasReplacement(renderers[i], counts[i]))
                            return AuthoringRendererResult.StaleMaterialApproval;
                    }
                    draw();
                    return AuthoringRendererResult.Rendered;
                }
                var inner = AuthoringRendererResult.Rendered;
                var status = selected[index].DrawPrepared(renderers[index], originals[index],
                    counts[index], () => inner = DrawAt(index + 1));
                return status == AuthoringRendererResult.Rendered ? inner : status;
            }
        }
    }
}
