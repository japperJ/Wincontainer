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
/// Pure parsing, validation, masking, and value-free formatting for the Images page
/// Build from Dockerfile dialog. Build Arguments values stay inside the request and are never
/// included in errors or Output Pane summaries.
/// </summary>
public static class ImageBuildForm
{
    public const char MaskCharacter = '\u2022';

    public static ImageBuildFormParseResult Parse(ImageBuildFormInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var tag = input.Tag?.Trim() ?? string.Empty;
        if (tag.Length == 0)
            return Invalid("Enter an image tag.");

        var contextPath = input.ContextPath?.Trim() ?? string.Empty;
        if (contextPath.Length == 0)
            return Invalid("Choose a build context folder.");

        var buildArgs = ParseKeyValueLines(input.BuildArguments, "Build argument", out var buildArgsError);
        if (buildArgsError is not null)
            return Invalid(buildArgsError);

        var labels = ParseKeyValueLines(input.Labels, "Label", out var labelsError);
        if (labelsError is not null)
            return Invalid(labelsError);

        return new ImageBuildFormParseResult(
            new ImageBuildRequest
            {
                Tag = tag,
                ContextPath = contextPath,
                Dockerfile = Optional(input.Dockerfile),
                BuildArgs = buildArgs,
                Target = Optional(input.Target),
                Labels = labels,
                NoCache = input.NoCache,
                Pull = input.Pull
            },
            null);
    }

    public static string MaskBuildArguments(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] != '\r' && chars[i] != '\n')
                chars[i] = MaskCharacter;
        }

        return new string(chars);
    }

    /// <summary>
    /// Reconstructs the real masked input text after the user edited the masked display text.
    /// The edit replaces the current selection at <paramref name="selectionStart"/> with the
    /// newly inserted characters from the proposed display text. Each displayed character other
    /// than line breaks maps 1:1 to one real character.
    /// </summary>
    public static string ApplyMaskedSelectionEdit(
        string? actualText,
        int selectionStart,
        int selectionLength,
        string? oldDisplayedText,
        string? proposedDisplayedText)
    {
        var actual = actualText ?? string.Empty;
        var oldDisplayed = oldDisplayedText ?? string.Empty;
        var proposed = proposedDisplayedText ?? string.Empty;

        var safeStart = Math.Clamp(selectionStart, 0, actual.Length);
        var safeRemoved = Math.Clamp(selectionLength, 0, actual.Length - safeStart);
        var displayedRemaining = Math.Max(0, oldDisplayed.Length - selectionLength);
        var insertedLength = Math.Max(0, proposed.Length - displayedRemaining);
        var insertedStart = Math.Min(safeStart, proposed.Length);
        insertedLength = Math.Min(insertedLength, proposed.Length - insertedStart);
        var inserted = proposed.Substring(insertedStart, insertedLength);

        return string.Concat(
            actual.AsSpan(0, safeStart),
            inserted,
            actual.AsSpan(safeStart + safeRemoved));
    }

    /// <summary>
    /// Formats the only line written to the Output Pane for a build result. It contains the tag
    /// and outcome classification, never captured output or Build Arguments values.
    /// </summary>
    public static string FormatOutputPaneSummary(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Success
            ? $"Built image {result.Tag}"
            : FormatFailureSummary(result.Tag, result.FailureKind, result.ExitCode);
    }

    /// <summary>
    /// Formats a value-free Output Pane summary for failures that never produced a build result,
    /// such as validation or policy responses.
    /// </summary>
    public static string FormatOutputPaneSummary(string tag, string? failureKind) =>
        FormatFailureSummary(tag, failureKind, exitCode: null);

    public static string? FormatDialogError(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Success)
            return null;

        return result.FailureKind switch
        {
            ImageBuildFailureKinds.PolicyBlocked =>
                "The image build was blocked by WSLC registry policy. Add the base image registry to "
                + "WSLContainerRegistryAllowlist or use an allowlisted base image.",
            ImageBuildFailureKinds.Timeout =>
                "The image build timed out and was stopped. Partial output is shown below.",
            _ => $"The image build failed with exit code {result.ExitCode}. See the output below for details."
        };
    }

    public static string? FormatDialogErrorTitle(string? failureKind)
    {
        if (failureKind is null)
            return null;

        return failureKind switch
        {
            ImageBuildFailureKinds.PolicyBlocked => "Blocked by policy",
            ImageBuildFailureKinds.Timeout => "Build timed out",
            _ => "Build failed"
        };
    }

    public static string FormatDialogOutput(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Truncated)
            return result.Output;

        const string notice = "(output truncated to the last 256 KiB)";
        return string.IsNullOrEmpty(result.Output)
            ? notice
            : $"{notice}\n{result.Output}";
    }

    private static string FormatFailureSummary(string tag, string? failureKind, int? exitCode)
    {
        return failureKind switch
        {
            ImageBuildFailureKinds.PolicyBlocked => $"Image build blocked by policy for {tag}",
            ImageBuildFailureKinds.Timeout => $"Image build timed out for {tag}",
            _ when exitCode is not null => $"Image build failed for {tag} (exit code {exitCode.Value})",
            _ => $"Image build failed for {tag}"
        };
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
