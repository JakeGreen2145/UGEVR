using UGEVR.Controller;

static class ExecutorChecks
{
    internal static void Run()
    {
        var ready = ProfileHotReloadPlanner.Create(
            [HotReloadTier.VrReinit, HotReloadTier.Instant, HotReloadTier.ComponentReload],
            HotReloadCapabilities.Instant | HotReloadCapabilities.ComponentReload | HotReloadCapabilities.VrReinit);
        var deferred = ProfileHotReloadPlanner.Create([HotReloadTier.GameRestart], HotReloadCapabilities.None);
        var calls = new List<string>();
        var active = new HashSet<HotReloadTier>();

        Dictionary<HotReloadTier, HotReloadOperations> Operations(bool failApply = false, bool failRollback = false) =>
            ready.Execution.ToDictionary(tier => tier, tier => new HotReloadOperations(
                () =>
                {
                    calls.Add($"apply {tier}");
                    active.Add(tier);
                    if (tier == HotReloadTier.ComponentReload && failApply)
                        throw new InvalidOperationException("component replacement failed after mutation");
                },
                () =>
                {
                    calls.Add($"rollback {tier}");
                    if (tier == HotReloadTier.ComponentReload && failRollback)
                        throw new IOException("component restoration failed");
                    active.Remove(tier);
                }));

        var preview = ProfileHotReloadExecutor.DryRun(ready);
        Require(preview.Outcome == HotReloadOutcome.DryRun && preview.Plan.Execution.SequenceEqual(ready.Execution) &&
            preview.Apply.Count == 0 && preview.Rollback.Count == 0 && calls.Count == 0, "Dry run reports order without applying");
        var refusal = ProfileHotReloadExecutor.ExecuteApproved(deferred, new Dictionary<HotReloadTier, HotReloadOperations>());
        Require(refusal.Outcome == HotReloadOutcome.Deferred && refusal.Plan.Blockers.SequenceEqual(deferred.Blockers) &&
            refusal.Apply.Count == 0 && refusal.Rollback.Count == 0 && calls.Count == 0, "Deferred plan never binds or calls operations");

        var incomplete = Operations();
        incomplete.Remove(HotReloadTier.VrReinit);
        try
        {
            ProfileHotReloadExecutor.ExecuteApproved(ready, incomplete);
            throw new InvalidOperationException("Incomplete operations accepted");
        }
        catch (ArgumentException error) when (error.ParamName == "operations") { }
        Require(calls.Count == 0, "All operation bindings are checked before mutation");

        var success = ProfileHotReloadExecutor.ExecuteApproved(ready, Operations());
        Require(success.Outcome == HotReloadOutcome.Succeeded && success.PrimaryFailure == null && success.Rollback.Count == 0 &&
            success.Apply.Select(step => step.Tier).SequenceEqual(ready.Execution) && success.Apply.All(step => step.Failure == null) &&
            calls.SequenceEqual(["apply Instant", "apply ComponentReload", "apply VrReinit"]) && active.SetEquals(ready.Execution),
            "All tiers acknowledged in execution order");

        foreach (bool failRollback in new[] { false, true })
        {
            calls.Clear();
            active.Clear();
            var failure = ProfileHotReloadExecutor.ExecuteApproved(ready, Operations(failApply: true, failRollback: failRollback));
            Require(failure.Outcome == HotReloadOutcome.Failed &&
                failure.PrimaryFailure == new HotReloadFailure(typeof(InvalidOperationException).FullName!, "component replacement failed after mutation") &&
                failure.Apply.Select(step => step.Tier).SequenceEqual([HotReloadTier.Instant, HotReloadTier.ComponentReload]) &&
                failure.Rollback.Select(step => step.Tier).SequenceEqual([HotReloadTier.ComponentReload, HotReloadTier.Instant]) &&
                calls.SequenceEqual(["apply Instant", "apply ComponentReload", "rollback ComponentReload", "rollback Instant"]),
                "First failure stops execution and rolls back only the started prefix in reverse");
            var expectedRollbackFailure = failRollback
                ? new HotReloadFailure(typeof(IOException).FullName!, "component restoration failed") : null;
            Require(failure.Rollback[0].Failure == expectedRollbackFailure && failure.Rollback[1].Failure == null &&
                active.SetEquals(failRollback ? [HotReloadTier.ComponentReload] : []),
                "Rollback errors remain visible while earlier steps are restored");
        }

        Console.WriteLine("PASS hot reload dry run, deferred refusal, execution, reverse rollback, and error preservation");
    }

    static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
