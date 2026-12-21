using System.Numerics;

namespace UGEVR.Controller;

[Flags]
public enum HotReloadCapabilities { None = 0, Instant = 1, ComponentReload = 2, VrReinit = 4 }

public enum HotReloadDeferral { CapabilityUnavailable, GameRestartRequired }

public sealed record HotReloadBlocker(HotReloadTier Tier, HotReloadDeferral Reason);

/// <summary>A dry-run plan for one dependency group. No runtime work is performed.</summary>
public sealed class HotReloadPlan
{
    internal HotReloadPlan(HotReloadTier[] execution, HotReloadBlocker[] blockers)
    {
        Execution = Array.AsReadOnly(execution);
        Blockers = Array.AsReadOnly(blockers);
    }

    public IReadOnlyList<HotReloadTier> Execution { get; }
    public IReadOnlyList<HotReloadBlocker> Blockers { get; }
    public bool IsDeferred => Blockers.Count != 0;

    /// <summary>
    /// Returns the rollback order for the prefix that entered mutating work.
    /// Count a partially completed step as started so its restoration is included.
    /// </summary>
    public IReadOnlyList<HotReloadTier> RollbackForStartedSteps(int startedSteps)
    {
        if (startedSteps < 0 || startedSteps > Execution.Count)
            throw new ArgumentOutOfRangeException(nameof(startedSteps));
        if (startedSteps == 0) return Array.Empty<HotReloadTier>();
        var rollback = new HotReloadTier[startedSteps];
        for (int i = 0; i < startedSteps; i++)
            rollback[i] = Execution[startedSteps - 1 - i];
        return Array.AsReadOnly(rollback);
    }
}

public static class ProfileHotReloadPlanner
{
    public static HotReloadPlan Create(IEnumerable<HotReloadTier> classification, HotReloadCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(classification);
        const HotReloadCapabilities known = HotReloadCapabilities.Instant | HotReloadCapabilities.ComponentReload |
            HotReloadCapabilities.VrReinit;
        if ((capabilities & ~known) != HotReloadCapabilities.None)
            throw new ArgumentOutOfRangeException(nameof(capabilities));

        int seenMask = 0;
        foreach (var tier in classification)
        {
            if (tier is not (HotReloadTier.Instant or HotReloadTier.ComponentReload
                or HotReloadTier.VrReinit or HotReloadTier.GameRestart))
                throw new ArgumentOutOfRangeException(nameof(classification), tier, "Unclassified hot reload tier.");
            seenMask |= 1 << (int)tier;
        }

        int blockerCount = 0;
        for (int bit = 0; bit < 4; bit++)
        {
            if ((seenMask & (1 << bit)) == 0) continue;
            var tier = (HotReloadTier)bit;
            if (tier == HotReloadTier.GameRestart || (capabilities & RequiredCapability(tier)) == HotReloadCapabilities.None)
                blockerCount++;
        }

        if (blockerCount == 0)
        {
            int tierCount = BitOperations.PopCount((uint)seenMask);
            if (tierCount == 0) return new([], []);
            var tiers = new HotReloadTier[tierCount];
            int idx = 0;
            for (int bit = 0; bit < 4; bit++)
                if ((seenMask & (1 << bit)) != 0) tiers[idx++] = (HotReloadTier)bit;
            return new(tiers, []);
        }

        var blockers = new HotReloadBlocker[blockerCount];
        int blockerIndex = 0;
        for (int bit = 0; bit < 4; bit++)
        {
            if ((seenMask & (1 << bit)) == 0) continue;
            var tier = (HotReloadTier)bit;
            if (tier == HotReloadTier.GameRestart)
                blockers[blockerIndex++] = new(tier, HotReloadDeferral.GameRestartRequired);
            else if ((capabilities & RequiredCapability(tier)) == HotReloadCapabilities.None)
                blockers[blockerIndex++] = new(tier, HotReloadDeferral.CapabilityUnavailable);
        }

        return new([], blockers);
    }

    static HotReloadCapabilities RequiredCapability(HotReloadTier tier) => tier switch
    {
        HotReloadTier.Instant => HotReloadCapabilities.Instant,
        HotReloadTier.ComponentReload => HotReloadCapabilities.ComponentReload,
        HotReloadTier.VrReinit => HotReloadCapabilities.VrReinit,
        _ => HotReloadCapabilities.None
    };
}
