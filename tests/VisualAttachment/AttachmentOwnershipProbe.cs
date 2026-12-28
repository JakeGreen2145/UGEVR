using System;
using UnityEngine;

namespace Ugevr
{
    // Entry point for an explicitly staged cooperative scene. No startup hook,
    // discovery, deployment or player creation is performed here.
    public static class AttachmentOwnershipProbe
    {
        public static void Run(AuthoringBrowser browser, GameObject[] roots, MeshRenderer[] renderers,
            RebindingVisualAttachment[] attachments, Material shared, Material replacement, Material foreign,
            Action<GameObject> destroyImmediately, Action<string> report)
        {
            Require(renderers != null && attachments != null && renderers.Length == 3 && attachments.Length == 3 &&
                shared != null && replacement != null && foreign != null &&
                shared != replacement && shared != foreign && replacement != foreign &&
                destroyImmediately != null && report != null, "three explicit fixture objects and distinct assets");
            var handles = new AuthoringHandle[2];
            var bindings = new AuthoringMaterialBinding[2];
            var originals = new Vector3[3];
            var originalRotations = new Quaternion[3];
            var originalFlags = new bool[3];
            var sharedColor = shared.color;
            var replacementColor = replacement.color;
            var foreignColor = foreign.color;
            for (int i = 0; i < 3; i++)
            {
                var renderer = renderers[i];
                AuthoringHandle selected = null;
                Require(renderer != null && attachments[i].InspectTarget(roots, out selected) == AuthoringStatus.Unique &&
                    ReferenceEquals(selected.Target, renderer.gameObject) &&
                    attachments[i].ConfirmTarget(roots, selected) == AuthoringStatus.Unique, "approve exact fixture object");
                originals[i] = renderer.transform.localPosition;
                originalRotations[i] = renderer.transform.localRotation;
                originalFlags[i] = renderer.transform.hasChanged;
                Require(Slot(renderer, 0, shared) && Slot(renderer, 1, shared), "baseline shared slots");
                if (i == 2) continue;
                var selector = new AuthoringSelector(selected.Selector.SceneName, selected.Selector.Path,
                    typeof(MeshRenderer).AssemblyQualifiedName);
                Require(browser.Resolve(roots, selector, out handles[i]) == AuthoringStatus.Unique &&
                    ReferenceEquals(handles[i].Target, renderer), "approve exact mesh renderer");
                bindings[i] = new AuthoringMaterialBinding(handles[i], 0, replacement, 2, shared);
            }
            int before = DrawMask(roots, renderers, attachments, originals, originalRotations, originalFlags, 1);
            Require(before == 7, "all reviewed attachments draw before detach");
            report("OWNERSHIP_V1 before draws=" + before);

            RebindingVisualAttachment.DetachPreview detach;
            Require(RebindingVisualAttachment.PreviewDetach(new[] { attachments[0], attachments[1] }, out detach) ==
                AuthoringStatus.Complete && detach.Confirm() == AuthoringStatus.Complete, "confirm selected detach scope");
            int after = DrawMask(roots, renderers, attachments, originals, originalRotations, originalFlags, 2);
            Require(after == 4, "only the unrelated attachment draws after detach");
            report("OWNERSHIP_V1 after_detach draws=" + after);

            var materials = new AuthoringMaterialSetScope(bindings, true);
            int draws = 0;
            Require(materials.Render(browser, roots, handles, () =>
            {
                ++draws;
                Require(Slot(renderers[0], 0, replacement) && Slot(renderers[1], 0, replacement) &&
                    Slot(renderers[2], 0, shared) && Slot(renderers[2], 1, shared), "only approved slots borrowed");
                var slots = renderers[0].sharedMaterials;
                slots[1] = foreign;
                renderers[0].sharedMaterials = slots;
            }) == AuthoringRendererResult.Rendered && draws == 1, "material set drew once");
            Require(Slot(renderers[0], 0, shared) && Slot(renderers[0], 1, foreign) &&
                Slot(renderers[1], 0, shared) && Slot(renderers[1], 1, shared) &&
                Slot(renderers[2], 0, shared) && Slot(renderers[2], 1, shared), "restore borrowed slots and preserve edit");
            report("OWNERSHIP_V1 material draws=" + draws + " owned_restored=2 foreign_preserved=1 control_preserved=1");

            var partial = new InvalidOperationException("fixture draw stopped after the first receiver");
            int receiverMask = 0;
            try
            {
                materials.Render(browser, roots, handles, () =>
                {
                    Require(Slot(renderers[0], 0, replacement) && Slot(renderers[1], 0, replacement),
                        "both slots borrowed during partial draw");
                    receiverMask = 1;
                    throw partial;
                });
                throw new InvalidOperationException("fixture draw failure was swallowed");
            }
            catch (InvalidOperationException error)
            {
                if (!ReferenceEquals(error, partial)) throw;
            }
            Require(receiverMask == 1 && Slot(renderers[0], 0, shared) && Slot(renderers[1], 0, shared) &&
                Slot(renderers[0], 1, foreign) && Slot(renderers[2], 0, shared) && Slot(renderers[2], 1, shared),
                "partial draw restores both live renderers");
            report("OWNERSHIP_V1 partial receivers=" + receiverMask + " owned_restored=2 foreign_preserved=1 control_preserved=1");

            materials = new AuthoringMaterialSetScope(bindings, true);
            var failure = new InvalidOperationException("fixture draw fault after destruction");
            bool cleanupRefused = false;
            try
            {
                materials.Render(browser, roots, handles, () =>
                {
                    ++draws;
                    Require(Slot(renderers[0], 0, replacement) && Slot(renderers[1], 0, replacement),
                        "both slots borrowed before destruction");
                    destroyImmediately(renderers[1].gameObject);
                    Require(renderers[1] == null, "host destroyed the exact selected renderer synchronously");
                    throw failure;
                });
            }
            catch (AuthoringRendererRestorationException error)
            {
                cleanupRefused = ReferenceEquals(error.Operation, failure) && error.Restoration != null;
            }
            Require(cleanupRefused && draws == 2 && renderers[1] == null &&
                Slot(renderers[0], 0, shared) && Slot(renderers[0], 1, foreign) &&
                Slot(renderers[2], 0, shared) && Slot(renderers[2], 1, shared), "restore survivor, report destroyed target");
            Require(materials.Render(browser, roots, handles, () => ++draws) == AuthoringRendererResult.Disabled &&
                draws == 2, "failed set never draws again");
            Require(shared.color == sharedColor && replacement.color == replacementColor && foreign.color == foreignColor,
                "shared asset properties unchanged");
            report("OWNERSHIP_V1 destroyed draws=" + draws + " owned_restored=1 foreign_preserved=1 control_preserved=1 fault_retained=1 retired=1 assets_unchanged=1");
            report("OWNERSHIP_V1 complete");
        }

        static int DrawMask(GameObject[] roots, MeshRenderer[] renderers, RebindingVisualAttachment[] owners,
            Vector3[] originals, Quaternion[] rotations, bool[] flags, long frame)
        {
            int mask = 0;
            var sample = new VisualAttachmentSample(VisualSource.Hmd, frame,
                new RigidPose(new Position(8, 9, 10), Orientation.Identity), true);
            for (int i = 0; i < owners.Length; i++)
            {
                var transform = renderers[i].transform;
                int bit = 1 << i;
                AuthoringStatus status;
                owners[i].TryRender(roots, frame, sample, () =>
                {
                    Require(transform.position == new Vector3(8, 9, 10), "receiver sees applied world pose");
                    mask |= bit;
                }, out status);
                Require(transform.localPosition == originals[i] && transform.localRotation == rotations[i] &&
                    transform.hasChanged == flags[i], "attachment restores original local pose and flag");
            }
            return mask;
        }

        static bool Slot(MeshRenderer renderer, int slot, Material expected)
        {
            var slots = renderer.sharedMaterials;
            return slots != null && slots.Length == 2 && ReferenceEquals(slots[slot], expected);
        }

        static void Require(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException("Attachment ownership probe: " + message);
        }
    }
}
