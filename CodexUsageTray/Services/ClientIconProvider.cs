using System.Collections.Concurrent;
using System.Drawing;
using Windows.Management.Deployment;

namespace CodexUsageTray.Services;

/// <summary>
/// The Codex and Claude app icons, read from their installed packages (nothing is bundled). Returns null when the app
/// is not installed, so callers fall back to text.
/// </summary>
internal static class ClientIconProvider
{
    private static readonly int[] TargetSizes = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256];
    private static readonly ConcurrentDictionary<string, string?> AssetFolders = new();
    private static readonly ConcurrentDictionary<(string Client, int Size), Bitmap?> Icons = new();

    /// <summary>Resolves the install folders; call off the UI thread before the first <see cref="Get"/>.</summary>
    public static void Warm()
    {
        foreach (string client in new[] { "codex", "claude" })
        {
            AssetFolders.GetOrAdd(client, FindAssetFolder);
        }
    }

    /// <summary>The icon at roughly <paramref name="pixels"/> square, or null if unknown or not yet warmed.</summary>
    public static Bitmap? Get(string client, int pixels)
    {
        if (!AssetFolders.TryGetValue(client, out string? folder) || folder is null)
        {
            return null;
        }

        int size = PickSize(pixels);
        return Icons.GetOrAdd((client, size), key =>
        {
            string path = AssetPath(folder, key.Size);
            try { return File.Exists(path) ? new Bitmap(path) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        });
    }

    /// <summary>The icon file at roughly <paramref name="pixels"/> square, or null if the app is not installed.</summary>
    public static string? GetAssetPath(string client, int pixels)
    {
        string? folder = AssetFolders.GetOrAdd(client, FindAssetFolder);
        if (folder is null)
        {
            return null;
        }

        string path = AssetPath(folder, PickSize(pixels));
        return File.Exists(path) ? path : null;
    }

    private static int PickSize(int pixels) => TargetSizes.FirstOrDefault(candidate => candidate >= pixels, TargetSizes[^1]);

    private static string AssetPath(string folder, int size) =>
        Path.Combine(folder, $"Square44x44Logo.targetsize-{size}_altform-unplated.png");

    private static string? FindAssetFolder(string client)
    {
        string familyName = client == "codex" ? "OpenAI.Codex_2p2nqsd0c76g0" : "Claude_pzs8sxrjxfjjc";
        try
        {
            foreach (Windows.ApplicationModel.Package package in new PackageManager().FindPackagesForUser(string.Empty, familyName))
            {
                string folder = Path.Combine(package.InstalledLocation.Path, "assets");
                if (Directory.Exists(folder))
                {
                    return folder;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Runtime.InteropServices.COMException or FileNotFoundException)
        {
        }

        return null;
    }
}
