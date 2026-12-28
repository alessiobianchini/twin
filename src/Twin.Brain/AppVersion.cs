using System.Reflection;

namespace Twin.Brain;

/// <summary>The version this Brain was built as: the release tag in an image.</summary>
public static class AppVersion
{
    public static string Current { get; } = Clean(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>Drops the build metadata (+commit hash) that the SDK appends.</summary>
    public static string Clean(string? raw)
    {
        var version = raw?.Split('+')[0].Trim();
        return string.IsNullOrEmpty(version) ? "unknown" : version;
    }
}
