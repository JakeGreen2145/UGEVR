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
    public static HotReloadReceipt DryRun(HotReloadPlan plan) => new(HotReloadOutcome.DryRun, plan, [], []);

    /// <summary>The caller owns approval and verifies current runtime capability before calling.</summary>
    public static HotReloadReceipt ExecuteApproved(HotReloadPlan plan,
        IReadOnlyDictionary<HotReloadTier, HotReloadOperations> operations)
    {
        if (plan.IsDeferred)
            return new(HotReloadOutcome.Deferred, plan, [], []);

        // Bind the entire dependency group before calling any mutating delegate.
        var bound = new Dictionary<HotReloadTier, HotReloadOperations>();
        foreach (var tier in plan.Execution)
        {
            if (!operations.TryGetValue(tier, out var pair) || pair?.Apply == null || pair.Rollback == null)
                throw new ArgumentException($"Both operations are required for {tier}.", nameof(operations));
            bound.Add(tier, pair);
        }

        var applied = new List<HotReloadStepResult>();
        foreach (var tier in plan.Execution)
        {
            var result = Invoke(tier, bound[tier].Apply);
            applied.Add(result);
            if (result.Failure == null) continue;

            var rolledBack = new List<HotReloadStepResult>();
            foreach (var started in plan.RollbackForStartedSteps(applied.Count))
                rolledBack.Add(Invoke(started, bound[started].Rollback));
            return new(HotReloadOutcome.Failed, plan, applied.AsReadOnly(), rolledBack.AsReadOnly());
        }

        return new(HotReloadOutcome.Succeeded, plan, applied.AsReadOnly(), []);
    }

    static HotReloadStepResult Invoke(HotReloadTier tier, Action action)
    {
        try
        {
            action();
            return new(tier, null);
        }
        catch (Exception error)
        {
            return new(tier, new(error.GetType().FullName ?? error.GetType().Name, error.Message));
        }
    }
}
