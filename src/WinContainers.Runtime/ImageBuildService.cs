using System.Text;
using WinContainers.Core;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime;

/// <summary>Thrown when an Image Build request fails validation before the engine is invoked.</summary>
public sealed class ImageBuildValidationException(string message) : Exception(message);

public sealed record ImageBuildPathIssue(string Setting, string Message);

public sealed record ImageBuildPathValidation(
    string ContextPath,
    string? Dockerfile,
    IReadOnlyList<ImageBuildPathIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Shared Runtime path for building an image from a Dockerfile. It owns path validation,
/// Build Arguments redaction, bounded output capture, timeout/cancellation handling, and
/// registry-policy classification so REST, MCP, AI, Compose, and UI share one behavior.
/// </summary>
public sealed class ImageBuildService
{
    public const int MaxOutputBytes = 256 * 1024;
    public const string RedactionPlaceholder = "***";

    private static readonly string[] PolicyIndicators =
    [
        "WSLC_E_REGISTRY_BLOCKED_BY_POLICY",
        "denied by policy",
        "blocked by policy",
        "could not resolve image due to policy"
    ];

    private readonly IWslcDriver _driver;

    public ImageBuildService(IWslcDriver driver)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
    }

    public async Task<ImageBuildResult> BuildAsync(ImageBuildRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var normalized = ValidateAndNormalize(request);
        var execution = await _driver.BuildImageAsync(normalized, ct);

        var combined = CombineOutput(execution.Stdout, execution.Stderr);
        var redacted = RedactBuildArgumentValues(combined, normalized.BuildArgs);

        var success = !execution.TimedOut && execution.ExitCode == 0;
        string? failureKind = null;

        if (execution.TimedOut)
        {
            failureKind = ImageBuildFailureKinds.Timeout;
            redacted = AppendLine(redacted, ImageBuildFailureGuidance.Timeout);
        }
        else if (execution.ExitCode != 0)
        {
            if (IsPolicyDenial(combined))
            {
                failureKind = ImageBuildFailureKinds.PolicyBlocked;
                redacted = AppendLine(redacted, ImageBuildFailureGuidance.PolicyBlocked);
            }
            else
            {
                failureKind = ImageBuildFailureKinds.BuildFailed;
                if (string.IsNullOrWhiteSpace(redacted))
                    redacted = $"wslc image build failed with exit code {execution.ExitCode}.";
            }
        }

        var (output, truncated) = BoundOutputTail(redacted, MaxOutputBytes);
        return new ImageBuildResult(
            success,
            normalized.Tag,
            output,
            truncated,
            execution.ExitCode,
            failureKind);
    }

    /// <summary>
    /// Validates the request and resolves ContextPath and Dockerfile to canonical full paths
    /// without invoking the engine. Relative Dockerfiles resolve against the Build Context;
    /// parent and absolute Dockerfile paths are allowed when the file exists.
    /// </summary>
    public static ImageBuildRequest ValidateAndNormalize(ImageBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Tag))
            throw new ImageBuildValidationException("An image build tag is required.");

        var paths = ResolveBuildPathsCore(
            request.ContextPath,
            request.Dockerfile,
            projectDirectory: null,
            allowProjectRelativeContext: false);
        if (!paths.IsValid)
            throw new ImageBuildValidationException(paths.Issues[0].Message);

        if (request.BuildArgs is not null)
        {
            foreach (var pair in request.BuildArgs)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ImageBuildValidationException("Build Argument names must not be blank.");
                if (pair.Key.Contains('=', StringComparison.Ordinal))
                    throw new ImageBuildValidationException("Build Argument names must not contain '='.");
            }
        }

        var normalized = request with
        {
            ContextPath = paths.ContextPath,
            Dockerfile = paths.Dockerfile
        };

        try
        {
            WslcCommands.ValidateImageBuildRequest(normalized);
        }
        catch (ArgumentException ex)
        {
            throw new ImageBuildValidationException(ex.Message);
        }

        return normalized;
    }

    /// <summary>
    /// Resolves a Compose Build Context (relative to <paramref name="projectDirectory"/> when
    /// known) and optional Dockerfile with the same rules as <see cref="ValidateAndNormalize"/>,
    /// returning best-effort normalized model paths plus any path diagnostics instead of throwing.
    /// </summary>
    public static ImageBuildPathValidation ResolveBuildPaths(
        string? rawContext,
        string? rawDockerfile = null,
        string? projectDirectory = null) =>
        ResolveBuildPathsCore(
            rawContext,
            rawDockerfile,
            projectDirectory,
            allowProjectRelativeContext: true);

    private static ImageBuildPathValidation ResolveBuildPathsCore(
        string? rawContext,
        string? rawDockerfile,
        string? projectDirectory,
        bool allowProjectRelativeContext)
    {
        var issues = new List<ImageBuildPathIssue>();
        var contextResolution = ResolveContextPath(
            rawContext,
            projectDirectory,
            allowProjectRelativeContext);
        if (contextResolution.Error is not null)
            issues.Add(new ImageBuildPathIssue(ComposeBuildSettings.Context, contextResolution.Error));

        var contextValid = issues.Count == 0;
        string? dockerfile = null;
        if (!string.IsNullOrWhiteSpace(rawDockerfile))
        {
            var dockerfileResolution = ResolveDockerfilePath(rawDockerfile, contextResolution.Path);
            dockerfile = dockerfileResolution.Path;
            if (contextValid && dockerfileResolution.Error is not null)
                issues.Add(new ImageBuildPathIssue(ComposeBuildSettings.Dockerfile, dockerfileResolution.Error));
        }

        return new ImageBuildPathValidation(contextResolution.Path, dockerfile, issues);
    }

    private static (string Path, string? Error) ResolveContextPath(
        string? rawContext,
        string? projectDirectory,
        bool allowProjectRelativeContext)
    {
        if (string.IsNullOrWhiteSpace(rawContext))
            return (rawContext ?? string.Empty, "A Build Context path is required.");

        var validationError = ValidatePath(
            rawContext,
            "The Build Context cannot be '-' because stdin builds are not supported.",
            "Build Context path");
        if (validationError is not null)
            return (rawContext, validationError);

        string candidate;
        if (Path.IsPathFullyQualified(rawContext))
        {
            candidate = rawContext;
        }
        else if (!allowProjectRelativeContext)
        {
            return (rawContext, "The Build Context path must be a fully qualified directory path.");
        }
        else if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            return (rawContext,
                "The relative Build Context cannot be resolved because no Compose project directory is known.");
        }
        else
        {
            try
            {
                candidate = Path.GetFullPath(rawContext, projectDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return (rawContext, "The Build Context path is not a valid filesystem path.");
            }

            var candidateError = ValidatePath(
                candidate,
                "The Build Context cannot be '-' because stdin builds are not supported.",
                "Build Context path");
            if (candidateError is not null)
                return (candidate, candidateError);
        }

        string contextPath;
        try
        {
            contextPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (candidate, "The Build Context path is not a valid filesystem path.");
        }

        if (!Directory.Exists(contextPath))
            return (candidate, "The Build Context path must be an existing directory.");

        return (contextPath, null);
    }

    private static (string? Path, string? Error) ResolveDockerfilePath(
        string? rawDockerfile,
        string contextPath)
    {
        if (string.IsNullOrWhiteSpace(rawDockerfile))
            return (null, null);

        var validationError = ValidatePath(
            rawDockerfile,
            "The Dockerfile cannot be '-' because stdin Dockerfiles are not supported.",
            "Dockerfile path");
        if (validationError is not null)
        {
            var bestEffortPath = IsStdin(rawDockerfile)
                ? rawDockerfile
                : ResolveDockerfileCandidate(rawDockerfile, contextPath).Path;
            return (bestEffortPath, validationError);
        }

        var candidate = ResolveDockerfileCandidate(rawDockerfile, contextPath);
        if (candidate.Error is not null)
            return (rawDockerfile, candidate.Error);

        if (!File.Exists(candidate.Path))
            return (candidate.Path, "The Dockerfile must resolve to an existing file.");

        return (candidate.Path, null);
    }

    private static (string Path, string? Error) ResolveDockerfileCandidate(
        string rawDockerfile,
        string contextPath)
    {
        try
        {
            if (Path.IsPathFullyQualified(rawDockerfile))
                return (Path.GetFullPath(rawDockerfile), null);
            if (!Path.IsPathFullyQualified(contextPath))
                return (rawDockerfile, null);
            return (Path.GetFullPath(rawDockerfile, contextPath), null);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (rawDockerfile, "The Dockerfile path is not a valid filesystem path.");
        }
    }

    /// <summary>
    /// Replaces every non-empty Build Arguments value with a placeholder. Longer values are
    /// replaced first so overlapping values cannot leave partial secret fragments behind.
    /// </summary>
    public static string RedactBuildArgumentValues(string? text, IReadOnlyDictionary<string, string>? buildArgs)
    {
        if (string.IsNullOrEmpty(text) || buildArgs is null || buildArgs.Count == 0)
            return text ?? string.Empty;

        var redacted = text;
        var values = buildArgs.Values
            .Where(value => !string.IsNullOrEmpty(value))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(value => value.Length)
            .ThenByDescending(value => value, StringComparer.Ordinal);

        foreach (var value in values)
            redacted = redacted.Replace(value, RedactionPlaceholder, StringComparison.Ordinal);

        return redacted;
    }

    internal static bool IsPolicyDenial(string? output)
    {
        if (string.IsNullOrEmpty(output))
            return false;

        return PolicyIndicators.Any(marker =>
            output.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    internal static (string Output, bool Truncated) BoundOutputTail(string? text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text))
            return (string.Empty, false);

        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
            return (text, false);

        var start = text.Length;
        var bytes = 0;
        while (start > 0)
        {
            var next = start - 1;
            if (char.IsLowSurrogate(text[next]) && next > 0 && char.IsHighSurrogate(text[next - 1]))
                next--;
            var charBytes = Encoding.UTF8.GetByteCount(text.AsSpan(next, start - next));
            if (bytes + charBytes > maxBytes)
                break;
            bytes += charBytes;
            start = next;
        }

        return (text[start..], true);
    }

    private static string CombineOutput(string? stdout, string? stderr)
    {
        var stdoutText = stdout?.Trim() ?? string.Empty;
        var stderrText = stderr?.Trim() ?? string.Empty;

        if (stdoutText.Length == 0)
            return stderrText;
        if (stderrText.Length == 0)
            return stdoutText;
        return $"{stdoutText}\n{stderrText}";
    }

    private static string AppendLine(string text, string line) =>
        string.IsNullOrEmpty(text) ? line : $"{text}\n{line}";

    private static string? ValidatePath(string path, string stdinMessage, string description)
    {
        if (IsStdin(path))
            return stdinMessage;
        if (path.Any(char.IsControl))
            return $"The {description} must not contain control characters.";
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || path.StartsWith("//?/", StringComparison.Ordinal)
            || path.StartsWith("//./", StringComparison.Ordinal))
            return $"The {description} must not use a device namespace path.";
        return null;
    }

    private static bool IsStdin(string path) =>
        string.Equals(path.Trim(), "-", StringComparison.Ordinal);
}
