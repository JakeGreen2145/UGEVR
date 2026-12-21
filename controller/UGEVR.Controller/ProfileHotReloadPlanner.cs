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
        return Array.AsReadOnly(Execution.Take(startedSteps).Reverse().ToArray());
    }
}

public static class ProfileHotReloadPlanner
{
    public static HotReloadPlan Create(IEnumerable<HotReloadTier> classification, HotReloadCapabilities capabilities)
    {
        const HotReloadCapabilities known = HotReloadCapabilities.Instant | HotReloadCapabilities.ComponentReload |
            HotReloadCapabilities.VrReinit;
        if ((capabilities & ~known) != HotReloadCapabilities.None)
            throw new ArgumentOutOfRangeException(nameof(capabilities));

        var tiers = classification.Distinct().Order().ToArray();
        var blockers = new List<HotReloadBlocker>();
        foreach (var tier in tiers)
        {
            var required = tier switch
            {
                HotReloadTier.Instant => HotReloadCapabilities.Instant,
                HotReloadTier.ComponentReload => HotReloadCapabilities.ComponentReload,
                HotReloadTier.VrReinit => HotReloadCapabilities.VrReinit,
                HotReloadTier.GameRestart => HotReloadCapabilities.None,
                _ => throw new ArgumentOutOfRangeException(nameof(classification), tier, "Unclassified hot reload tier.")
            };
            if (tier == HotReloadTier.GameRestart)
                blockers.Add(new(tier, HotReloadDeferral.GameRestartRequired));
            else if ((capabilities & required) == HotReloadCapabilities.None)
                blockers.Add(new(tier, HotReloadDeferral.CapabilityUnavailable));
        }

        return new(blockers.Count == 0 ? tiers : [], blockers.ToArray());
    }
}
