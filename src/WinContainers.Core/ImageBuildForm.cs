namespace WinContainers.Core;

/// <summary>Raw text input collected by the Build from Dockerfile dialog.</summary>
public sealed record ImageBuildFormInput(
    string? ContextPath,
    string? Dockerfile,
    string? Tag,
    string? BuildArguments,
    string? Target,
    string? Labels,
    bool NoCache,
    bool Pull);

/// <summary>
/// Result of parsing the Build from Dockerfile dialog. When invalid, <see cref="Error"/> is a
/// user-facing message that never contains Build Arguments values.
/// </summary>
public sealed record ImageBuildFormParseResult(ImageBuildRequest? Request, string? Error)
{
    public bool IsValid => Request is not null && Error is null;
}

/// <summary>
/// Pure parsing and validation for the Images page Build from Dockerfile dialog.
/// Build Arguments values stay inside the request and are never included in errors.
/// </summary>
public static class ImageBuildForm
{
    public static ImageBuildFormParseResult Parse(ImageBuildFormInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var tag = input.Tag?.Trim() ?? string.Empty;
        if (tag.Length == 0)
            return Invalid("Enter an image tag.");

        var contextPath = input.ContextPath?.Trim() ?? string.Empty;
        if (contextPath.Length == 0)
            return Invalid("Choose a Build Context.");

        var buildArgs = ParseKeyValueLines(input.BuildArguments, "Build Argument", out var buildArgsError);
        if (buildArgsError is not null)
            return Invalid(buildArgsError);

        var labels = ParseKeyValueLines(input.Labels, "Label", out var labelsError);
        if (labelsError is not null)
            return Invalid(labelsError);

        var options = new ImageBuildOptions
        {
            ContextPath = contextPath,
            Dockerfile = Optional(input.Dockerfile),
            BuildArgs = buildArgs,
            Target = Optional(input.Target),
            Labels = labels,
            NoCache = input.NoCache,
            Pull = input.Pull
        };
        return new ImageBuildFormParseResult(options.ToImageBuildRequest(tag), null);
    }

    private static ImageBuildFormParseResult Invalid(string error) => new(null, error);

    private static string? Optional(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static IReadOnlyDictionary<string, string>? ParseKeyValueLines(
        string? text,
        string itemName,
        out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0)
                continue;

            var equalsIndex = line.IndexOf('=');
            if (equalsIndex < 0)
            {
                error = $"{itemName} line {index + 1} must use KEY=VALUE.";
                return null;
            }

            var key = line[..equalsIndex].Trim();
            if (key.Length == 0)
            {
                error = $"{itemName} line {index + 1} must have a name before '='.";
                return null;
            }

            if (result.ContainsKey(key))
            {
                error = $"{itemName} '{key}' is listed more than once.";
                return null;
            }

            result[key] = line[(equalsIndex + 1)..].Trim();
        }

        return result.Count == 0 ? null : result;
    }
}
