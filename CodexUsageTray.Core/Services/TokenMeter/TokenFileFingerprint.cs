namespace CodexUsageTray.Core.Services.TokenMeter;

internal sealed record TokenFileFingerprint(long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc, long WalLength, DateTime WalLastWriteTimeUtc)
{
    public static TokenFileFingerprint FromFile(FileInfo file)
    {
        file.Refresh();
        // Only SQLite sources have a write-ahead log; skip the extra stat for the thousands of log files.
        if (!file.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) && !file.Name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
        {
            return new TokenFileFingerprint(
                file.Exists ? file.Length : 0,
                file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue,
                file.Exists ? file.CreationTimeUtc : DateTime.MinValue,
                0,
                DateTime.MinValue);
        }

        FileInfo wal = new(file.FullName + "-wal");
        return new TokenFileFingerprint(
            file.Exists ? file.Length : 0,
            file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue,
            file.Exists ? file.CreationTimeUtc : DateTime.MinValue,
            wal.Exists ? wal.Length : 0,
            wal.Exists ? wal.LastWriteTimeUtc : DateTime.MinValue);
    }
}
