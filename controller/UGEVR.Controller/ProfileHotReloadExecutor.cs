namespace UGEVR.Controller;

public enum HotReloadOutcome { DryRun, Deferred, Succeeded, Failed }

public sealed record HotReloadFailure(string ExceptionType, string Message);
public sealed record HotReloadStepResult(HotReloadTier Tier, HotReloadFailure? Failure);
public sealed record HotReloadReceipt(
    HotReloadOutcome Outcome,
    HotReloadPlan Plan,
    IReadOnlyList<HotReloadStepResult> Apply,
    IReadOnlyList<HotReloadStepResult> Rollback)
{
    public HotReloadFailure? PrimaryFailure => Outcome == HotReloadOutcome.Failed ? Apply[^1].Failure : null;
}

/// <summary>
/// Apply returns only after acknowledgment. Rollback restores the prior state even if Apply partially failed.
/// Keep the prior state available until execution returns.
/// </summary>
public sealed record HotReloadOperations(Action Apply, Action Rollback);

public static class ProfileHotReloadExecutor
{
    // Profile settings are independent after the caller has folded dependencies
    // (e.g. a slot with a changed preset) into the restart partition.
    internal static HotReloadPlan LivePlan(IEnumerable<HotReloadTier> tiers) =>
        ProfileHotReloadPlanner.Create(tiers.Where(tier => tier != HotReloadTier.GameRestart),
            HotReloadCapabilities.Instant | HotReloadCapabilities.ComponentReload | HotReloadCapabilities.VrReinit);

    internal static Task<HotReloadReceipt> ExecuteLiveAsync(HotReloadPlan plan,
        Func<HotReloadTier, bool, Task> command) =>
        Run(plan, tier => tier switch
        {
            HotReloadTier.Instant or HotReloadTier.ComponentReload or HotReloadTier.VrReinit =>
                (() => command(tier, false), () => command(tier, true)),
            _ => null
        });

    public static HotReloadReceipt DryRun(HotReloadPlan plan) => new(HotReloadOutcome.DryRun, plan, [], []);

    /// <summary>The caller owns approval and verifies current runtime capability before calling.</summary>
    public static HotReloadReceipt ExecuteApproved(HotReloadPlan plan,
        IReadOnlyDictionary<HotReloadTier, HotReloadOperations> operations) =>
        Run(plan, tier => operations.TryGetValue(tier, out var pair) && pair?.Apply != null && pair.Rollback != null
            ? (() => Complete(pair.Apply), () => Complete(pair.Rollback)) : null).GetAwaiter().GetResult();

    static Task Complete(Action operation)
    {
        operation();
        return Task.CompletedTask;
    }

    static async Task<HotReloadReceipt> Run(HotReloadPlan plan,
        Func<HotReloadTier, (Func<Task> Apply, Func<Task> Rollback)?> find)
    {
        if (plan.IsDeferred)
            return new(HotReloadOutcome.Deferred, plan, [], []);

        // Bind the entire dependency group before calling any mutating delegate.
        var bound = new Dictionary<HotReloadTier, (Func<Task> Apply, Func<Task> Rollback)>();
        foreach (var tier in plan.Execution)
        {
            if (find(tier) is not { } pair || pair.Apply == null || pair.Rollback == null)
                throw new ArgumentException($"Both operations are required for {tier}.", "operations");
            bound.Add(tier, pair);
        }

        var applied = new List<HotReloadStepResult>();
        foreach (var tier in plan.Execution)
        {
            var result = await Invoke(tier, bound[tier].Apply).ConfigureAwait(false);
            applied.Add(result);
            if (result.Failure == null) continue;

            var rolledBack = new List<HotReloadStepResult>();
            foreach (var started in plan.RollbackForStartedSteps(applied.Count))
                rolledBack.Add(await Invoke(started, bound[started].Rollback).ConfigureAwait(false));
            return new(HotReloadOutcome.Failed, plan, applied.AsReadOnly(), rolledBack.AsReadOnly());
        }

        return new(HotReloadOutcome.Succeeded, plan, applied.AsReadOnly(), []);
    }

    static async Task<HotReloadStepResult> Invoke(HotReloadTier tier, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return new(tier, null);
        }
        catch (Exception error)
        {
            return new(tier, new(error.GetType().FullName ?? error.GetType().Name, error.Message));
        }
    }
}
