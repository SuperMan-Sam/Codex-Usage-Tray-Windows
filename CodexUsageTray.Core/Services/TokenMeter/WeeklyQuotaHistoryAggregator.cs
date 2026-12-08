using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public static class WeeklyQuotaHistoryAggregator
{
    private const int ResetToleranceSeconds = 60;

    public static WeeklyQuotaHistory Build(IEnumerable<WeeklyQuotaSample> samples)
    {
        List<WeeklyQuotaSample> ordered = samples
            .Where(sample => sample.UsedPercent is >= 0 and <= 100 && sample.FirstObservedAt <= sample.LastObservedAt)
            .OrderBy(sample => sample.ResetsAt)
            .ToList();
        if (ordered.Count == 0)
        {
            return WeeklyQuotaHistory.Empty;
        }

        decimal total = 0;
        decimal peak = 0;
        long? cycleReset = null;
        int cycles = 0;
        List<WeeklyQuotaCycle> details = [];
        List<WeeklyQuotaSample> cluster = [];
        foreach (WeeklyQuotaSample sample in ordered)
        {
            // Historical snapshots drift by up to tens of seconds for one reset.
            // Anchor to the first reset so successive small drifts cannot merge weeks.
            if (cycleReset is null || sample.ResetsAt - cycleReset.Value > ResetToleranceSeconds)
            {
                if (cluster.Count > 0) { details.Add(BuildCycle(cluster)); cluster.Clear(); }
                total += peak;
                peak = sample.UsedPercent;
                cycleReset = sample.ResetsAt;
                cycles++;
            }
            else
            {
                peak = Math.Max(peak, sample.UsedPercent);
            }
            cluster.Add(sample);
        }

        if (cluster.Count > 0) { details.Add(BuildCycle(cluster)); }

        return new WeeklyQuotaHistory(total + peak, cycles,
            ordered.Min(sample => sample.FirstObservedAt), ordered.Max(sample => sample.LastObservedAt)) { Cycles = details };
    }

    private static WeeklyQuotaCycle BuildCycle(List<WeeklyQuotaSample> samples) => new(samples[0].ResetsAt,
        samples.Max(sample => sample.UsedPercent), samples.Min(sample => sample.FirstObservedAt),
        samples.Max(sample => sample.LastObservedAt), samples.Count);
}
