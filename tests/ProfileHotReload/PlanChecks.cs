using UGEVR.Controller;

static class PlanChecks
{
    internal static void Run()
    {
        const HotReloadCapabilities all = HotReloadCapabilities.Instant | HotReloadCapabilities.ComponentReload |
            HotReloadCapabilities.VrReinit;
        var classified = ProfileHotReload.ClassifySet(
            ["Rendering.RenderScale", "Tracking.CameraSlot"], [AdaptationChange.Overlay]);
        var plan = ProfileHotReloadPlanner.Create(classified.Reverse().Append(HotReloadTier.Instant), all);
        Require(!plan.IsDeferred && plan.Execution.SequenceEqual(
            [HotReloadTier.Instant, HotReloadTier.ComponentReload, HotReloadTier.VrReinit]), "Deterministic, deduplicated execution");
        Require(plan.RollbackForStartedSteps(0).Count == 0, "No rollback before the first mutation");
        Require(plan.RollbackForStartedSteps(2).SequenceEqual([HotReloadTier.ComponentReload, HotReloadTier.Instant]),
            "A partially mutated step rolls back first and the unstarted VR step is excluded");
        Require(plan.RollbackForStartedSteps(3).SequenceEqual(plan.Execution.Reverse()), "Full rollback reverses execution");
        Reject(() => plan.RollbackForStartedSteps(-1));
        Reject(() => plan.RollbackForStartedSteps(4));

        var partial = ProfileHotReloadPlanner.Create(classified, all & ~HotReloadCapabilities.ComponentReload);
        Require(partial.IsDeferred && partial.Execution.Count == 0 && partial.RollbackForStartedSteps(0).Count == 0 &&
            partial.Blockers.SequenceEqual([new HotReloadBlocker(HotReloadTier.ComponentReload, HotReloadDeferral.CapabilityUnavailable)]),
            "A missing tier defers the whole dependency group even if a higher tier is supported");
        Reject(() => partial.RollbackForStartedSteps(1));

        var restart = ProfileHotReloadPlanner.Create(
            [HotReloadTier.GameRestart, HotReloadTier.Instant], HotReloadCapabilities.None);
        Require(restart.IsDeferred && restart.Execution.Count == 0 && restart.Blockers.SequenceEqual(
            [new HotReloadBlocker(HotReloadTier.Instant, HotReloadDeferral.CapabilityUnavailable),
             new HotReloadBlocker(HotReloadTier.GameRestart, HotReloadDeferral.GameRestartRequired)]),
            "Restart and missing capabilities stay distinct and produce no execution");
        Require(ProfileHotReloadPlanner.Create([HotReloadTier.GameRestart], all).IsDeferred, "Live capabilities never authorize a restart");
        var empty = ProfileHotReloadPlanner.Create([], HotReloadCapabilities.None);
        Require(!empty.IsDeferred && empty.Execution.Count == 0 && empty.Blockers.Count == 0, "An empty group is a no-op");
        Reject(() => ProfileHotReloadPlanner.Create([(HotReloadTier)99], all));
        Reject(() => ProfileHotReloadPlanner.Create(classified, (HotReloadCapabilities)8));

        Console.WriteLine("PASS dry-run execution order, capability deferrals, and started-prefix rollback");
    }

    static void Reject(Action operation)
    {
        try { operation(); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Invalid planning input was accepted.");
    }

    static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
