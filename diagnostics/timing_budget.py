"""Compare a single series of measured milliseconds with the 90 Hz target."""
import math


def budget_90hz(values):
    budget = 1000 / 90
    intervals = sorted(v for v in values if v > 0)
    on_time = sum(ms <= budget for ms in intervals)
    p95 = None
    if intervals:
        # Linear interpolation between adjacent observations, including both endpoints.
        rank = (len(intervals) - 1) * .95
        low = math.floor(rank)
        p95 = intervals[low] + (rank - low) * (intervals[math.ceil(rank)] - intervals[low])
    return dict(budget_ms=budget, within_budget=on_time, over_budget=len(intervals) - on_time,
                p95_ms=p95)
