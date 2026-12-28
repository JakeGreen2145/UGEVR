using System;
using Ugevr;

internal static class EyeTargetRecoveryChecks
{
    public static void Run(Action<bool, string> assert)
    {
        var original = new object();
        var replacement = new object();
        var initial = new EyeTargetSize(2800, 2100, "auto", 4096);
        var capped = new EyeTargetSize(5600, 4200, "auto", 4096);
        var wider = new EyeTargetSize(1401, 1050, "1", 4096);
        var taller = new EyeTargetSize(1400, 1051, "1", 4096);
        var recovery = new EyeTargetRecovery<object>(initial, original);

        void Reject(Action action, string label)
        {
            bool rejected = false;
            try { action(); }
            catch (InvalidOperationException) { rejected = true; }
            assert(rejected, label);
        }
        object Unexpected(EyeTargetSize _) => throw new Exception("Allocated without the matching drain acknowledgment.");

        assert(!recovery.Complete(1, Unexpected), "No completion without an outstanding replacement");
        assert(!recovery.Request(capped, true, 1) && !recovery.Pending &&
               recovery.Current == original && recovery.Size.RecommendedWidth == 5600 &&
               recovery.Size.RecommendedHeight == 4200 && recovery.Size.Width == 1400 && recovery.Size.Height == 1050,
               "Capped dimensions reuse intact targets and refresh the reported recommendation");
        Reject(() => recovery.Request(wider, true, 0), "A replacement requires a nonzero drain generation");
        assert(!recovery.Pending && recovery.Current == original && recovery.Size == capped,
               "Invalid generation leaves the capped targets untouched");
        assert(recovery.Request(wider, true, 7), "Width change requests a replacement");
        Reject(() => recovery.Request(taller, true, 8), "A second request cannot overwrite the pending allocation");
        assert(!recovery.Complete(6, Unexpected) && !recovery.Complete(8, Unexpected) && recovery.Pending &&
               recovery.Current == original && recovery.Size == capped,
               "Neither stale nor future acknowledgments commit the resize");
        int allocations = 0;
        assert(recovery.Complete(7, size =>
        {
            allocations++;
            assert(size == wider && recovery.Current == original && recovery.Size == capped,
                   "Old targets remain current until the requested allocation succeeds");
            return replacement;
        }) && allocations == 1 && !recovery.Pending && recovery.Current == replacement && recovery.Size == wider,
               "Matching acknowledgment commits exactly one target set");
        assert(!recovery.Complete(7, Unexpected), "A duplicate acknowledgment cannot allocate twice");
        Reject(() => recovery.Request(taller, true, 9), "A second resize cannot retire another set");
        Reject(() => recovery.Request(wider, false, 10), "Target loss cannot bypass the retirement limit");
        assert(!recovery.Pending && recovery.Current == replacement && recovery.Size == wider,
               "Rejected replacements preserve the committed target set");

        assert(recovery.Request(capped, true, 11, true) &&
               recovery.Complete(11, Unexpected, (set, _) => set == original, null) && recovery.Current == original,
               "Live rollback swaps the retained set after the exact drain, without allocation");
        assert(recovery.Request(taller, true, 12, true), "Stage a third live size");
        Reject(() => recovery.Complete(12, Unexpected, null, null), "Never release retired eyes on a drain without a GPU fence");
        assert(recovery.Current == original && recovery.Size == capped && !recovery.Pending,
               "Missing fence preserves the live pair");
        object released = null;
        var third = new object();
        assert(recovery.Request(taller, true, 13, true) &&
               !recovery.Complete(12, Unexpected, null, set => released = set) && released == null &&
               recovery.Complete(13, _ => third, null, set => released = set) &&
               released == replacement && recovery.Current == third && recovery.Size == taller,
               "Only a matching fenced drain can recycle the older retired set");

        recovery = new EyeTargetRecovery<object>(initial, original);
        assert(recovery.Request(taller, true, 11), "Height change requests a replacement");
        recovery.Cancel();
        assert(!recovery.Pending && !recovery.Complete(11, Unexpected) &&
               recovery.Current == original && recovery.Size == initial,
               "Cancellation discards the request and ignores its late acknowledgment");
        foreach (bool throws in new[] { false, true })
        {
            ulong generation = throws ? 13UL : 12UL;
            assert(recovery.Request(wider, true, generation), "Retry after cancellation or allocation failure");
            if (throws)
            {
                var failure = new Exception("Fixture allocation failure");
                Exception observed = null;
                try { recovery.Complete(generation, _ => throw failure); }
                catch (Exception error) { observed = error; }
                assert(observed == failure, "Allocator exceptions propagate unchanged");
            }
            else Reject(() => recovery.Complete(generation, _ => null), "Null targets cannot be committed");
            assert(!recovery.Pending && recovery.Size == initial && recovery.Current == original &&
                   !recovery.Complete(generation, Unexpected),
                   "Failed allocation clears the request without replacing the original targets");
        }
        assert(recovery.Request(initial, false, 14), "Missing targets require a fresh allocation");
        Reject(() => recovery.Complete(14, _ => original), "Returning the lost targets cannot repair them");
        assert(!recovery.Pending && recovery.Current == original && recovery.Size == initial,
               "An aliased replacement does not consume the retirement slot");
        assert(recovery.Request(initial, false, 15) && recovery.Pending &&
               recovery.Complete(15, _ => replacement) && !recovery.Pending &&
               recovery.Current == replacement && recovery.Size == initial,
               "Loss at unchanged dimensions can still recover after unsuccessful requests");
        assert(!recovery.Request(capped, true, 16) && !recovery.Pending &&
               recovery.Size == capped && recovery.Current == replacement,
               "Metadata-only changes remain possible after one successful retirement");
    }
}
