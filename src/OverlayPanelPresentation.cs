using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    public enum OverlayPanelFollow { HeadFollow, Fixed }

    internal sealed class OverlayPanelPlacement
    {
        readonly bool locked;
        RigidPose openingHead;
        ulong generation;
        long selection;

        internal OverlayPanelPlacement(OverlayPanelFollow follow)
        {
            if (follow != OverlayPanelFollow.HeadFollow && follow != OverlayPanelFollow.Fixed)
                throw new ArgumentOutOfRangeException(nameof(follow));
            locked=follow==OverlayPanelFollow.Fixed;
        }

        internal RigidPose Select(ulong nextGeneration,long nextSelection,RigidPose head)
        {
            if (!locked) return head;
            if (nextGeneration!=generation || nextSelection!=selection)
            {
                openingHead=head;
                generation=nextGeneration;
                selection=nextSelection;
            }
            return openingHead;
        }

        internal bool Fixed => locked;
        internal void Clear() { selection=0; }
    }

    // Only existing active screen-overlay roots are admitted by the caller.
    // Never add a CanvasGroup or touch a separate world-space canvas.
    internal sealed class OverlayOpacityLease
    {
        struct Entry
        {
            internal Canvas Root;
            internal CanvasGroup Group;
            internal float Original, Applied;
            internal bool Attempted;
        }

        static bool ValidAlpha(float value) => value>=0 && value<=1;
        readonly Entry[] entries;
        readonly List<CanvasGroup> rootGroups=new List<CanvasGroup>();
        readonly List<CanvasGroup> descendants=new List<CanvasGroup>();

        internal bool Applied { get; private set; }

        internal OverlayOpacityLease(Canvas[] roots,float multiplier)
        {
            if (!ValidAlpha(multiplier)) throw new ArgumentOutOfRangeException(nameof(multiplier));
            entries=new Entry[roots.Length];
            for (int i=0;i<roots.Length;i++)
            {
                var root=roots[i];
                var group=GetGroup(root);
                var original=group.alpha;
                if (!ValidAlpha(original))
                    throw new InvalidOperationException("Captured HUD root has invalid opacity: "+root.name);
                entries[i]=new Entry {Root=root,Group=group,Original=original,Applied=original*multiplier};
            }
        }

        // In Unity 2017 CanvasGroup derives directly from Component, without an enabled flag.
        internal static bool IsGroupActive(Component group)
        {
            var behaviour = group as Behaviour;
            return behaviour != null ? behaviour.isActiveAndEnabled : group.gameObject.activeInHierarchy;
        }

        CanvasGroup GetGroup(Canvas root)
        {
            if (root==null) throw new InvalidOperationException("Captured HUD root disappeared.");
            try
            {
                root.GetComponents(rootGroups);
                if (rootGroups.Count!=1 || rootGroups[0]==null || !IsGroupActive(rootGroups[0]))
                    throw new InvalidOperationException("Captured HUD opacity needs one active root CanvasGroup: "+root.name);
                var group=rootGroups[0];
                root.GetComponentsInChildren(true,descendants);
                if (descendants.Count>8192)
                    throw new InvalidOperationException("Captured HUD opacity group inventory exceeds its bound.");
                for (int i=0;i<descendants.Count;++i)
                {
                    var child=descendants[i];
                    if (child!=null && child!=group && child.ignoreParentGroups)
                        throw new InvalidOperationException("Captured HUD opacity cannot cross an inherited-opacity override: "+root.name);
                }
                return group;
            }
            finally
            {
                rootGroups.Clear();
                descendants.Clear();
            }
        }

        void Verify(bool applied)
        {
            for (int i=0;i<entries.Length;++i)
            {
                var entry=entries[i];
                if (GetGroup(entry.Root)!=entry.Group || entry.Group.alpha!=(applied?entry.Applied:entry.Original))
                    throw new InvalidOperationException("Captured HUD opacity ownership changed during the pair.");
            }
        }

        internal void Apply()
        {
            Verify(false);
            for (int i=0;i<entries.Length;++i)
            {
                var entry=entries[i];
                if (entry.Original==entry.Applied) continue;
                if (GetGroup(entry.Root)!=entry.Group || entry.Group.alpha!=entry.Original)
                    throw new InvalidOperationException("Captured HUD opacity changed before its setter.");
                entries[i].Attempted=true;
                entry.Group.alpha=entry.Applied;
            }
            Verify(true);
            Applied=true;
        }

        internal void VerifyApplied()
        {
            if (Applied) Verify(true);
        }

        internal void VerifyRestored() => Verify(false);

        internal void Restore(Action<string> conflict)
        {
            for (int i=0;i<entries.Length;++i)
            {
                var entry=entries[i];
                if (!entry.Attempted) continue;
                try
                {
                    var group=entry.Group;
                    if (group==null) { conflict("Captured HUD opacity group was destroyed."); continue; }
                    if (group.alpha==entry.Original) continue;
                    if (group.alpha!=entry.Applied)
                    {
                        conflict("Captured HUD opacity changed while borrowed; current opacity preserved.");
                        continue;
                    }
                    group.alpha=entry.Original;
                    if (group.alpha!=entry.Original)
                        conflict("Captured HUD opacity did not retain the original value.");
                }
                catch (Exception error) { conflict("Captured HUD opacity restoration failed: "+error.Message); }
            }
            Applied=false;
        }
    }
}
