namespace WinContainers.Core.Compose;

/// <summary>
/// Shared Compose build setting keys used in review rows, path diagnostics, and parser
/// diagnostics. The values are part of the review payload contract and must stay stable.
/// </summary>
public static class ComposeBuildSettings
{
    public const string Build = "build";
    public const string Prefix = "build.";
    public const string Context = "build.context";
    public const string Dockerfile = "build.dockerfile";
    public const string Labels = "build.labels";

    public static string ForKey(string key) => $"{Prefix}{key}";

    public static bool IsBuildSetting(string setting) =>
        string.Equals(setting, Build, StringComparison.Ordinal)
        || setting.StartsWith(Prefix, StringComparison.Ordinal);
}
