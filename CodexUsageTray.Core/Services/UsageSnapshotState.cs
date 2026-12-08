using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services;

public static class UsageSnapshotState
{
    public static UsageSnapshot Merge(UsageSnapshot previous, UsageSnapshot incoming)
    {
        if (incoming.HasLimits && incoming.RefreshError is null)
        {
            return incoming;
        }

        // Never attach a failed refresh from a known different account to old values.
        bool sameAccount = incoming.AccountKey is null || incoming.AccountKey == previous.AccountKey;
        if (previous.HasLimits && sameAccount)
        {
            return previous with
            {
                RefreshError = incoming.RefreshError ?? incoming.Status.ToString(),
                LastAttemptAt = incoming.LastAttemptAt ?? incoming.CapturedAt,
            };
        }

        return incoming;
    }
}
