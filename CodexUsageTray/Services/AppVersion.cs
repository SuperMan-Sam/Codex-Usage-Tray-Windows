using System.Reflection;

namespace CodexUsageTray.Services;

internal static class AppVersion
{
    /// <summary>The installed package version (e.g. 1.3.0.2), falling back to the assembly version when unpackaged.</summary>
    public static string Current { get; } = Read();

    private static string Read()
    {
        try
        {
            Windows.ApplicationModel.PackageVersion version = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // No package identity.
        }

        Assembly assembly = typeof(AppVersion).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "?";
    }
}
