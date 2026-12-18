namespace WinContainers.Core;

using System.Text.RegularExpressions;

public static class WslVersionParser
{
    private static readonly Regex SemanticVersionPattern = new(
        @"\b\d+\.\d+\.\d+(?:\.\d+)?\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static Version MinimumVersion { get; } = new(2, 9, 3);

    /// <summary>
    /// Extracts the installed WSL version from "wsl --version" output.
    /// Prefers the version token on a line beginning with the WSL label,
    /// then falls back to the first semantic version token anywhere.
    /// Returns null when no version can be parsed.
    /// </summary>
    public static Version? Parse(string? versionOutput)
    {
        if (string.IsNullOrWhiteSpace(versionOutput))
        {
            return null;
        }

        var normalized = versionOutput.Replace("\0", string.Empty, StringComparison.Ordinal);
        var lines = normalized.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            var trimmed = TrimLine(line);
            if (!HasWslLabel(trimmed))
            {
                continue;
            }

            if (TryParseFirstVersion(trimmed, out var version))
            {
                return version;
            }
        }

        foreach (var line in lines)
        {
            if (TryParseFirstVersion(line, out var version))
            {
                return version;
            }
        }

        return null;
    }

    public static bool IsSupported(Version? version) =>
        version is not null && version >= MinimumVersion;

    private static bool HasWslLabel(string line)
    {
        const string label = "WSL";
        if (!line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return line.Length == label.Length || !char.IsLetterOrDigit(line[label.Length]);
    }

    private static bool TryParseFirstVersion(string line, out Version? version)
    {
        var match = SemanticVersionPattern.Match(line);
        if (match.Success && Version.TryParse(match.Value, out var parsed))
        {
            version = parsed;
            return true;
        }

        version = null;
        return false;
    }

    private static string TrimLine(string line) => line.Trim().TrimStart('\uFEFF');
}
