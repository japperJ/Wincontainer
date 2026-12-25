using System.Text;
using WinContainers.Core;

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

        var contextPath = NormalizeContextPath(request.ContextPath);
        var resolvedDockerfile = ResolveDockerfilePath(request.Dockerfile, contextPath);

        if (request.BuildArgs is not null)
        {
            foreach (var pair in request.BuildArgs)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ImageBuildValidationException("Build argument names must not be blank.");
                if (pair.Key.Contains('=', StringComparison.Ordinal))
                    throw new ImageBuildValidationException("Build argument names must not contain '='.");
            }
        }

        return request with
        {
            ContextPath = contextPath,
            Dockerfile = resolvedDockerfile
        };
    }

    /// <summary>
    /// Resolves a Compose build context (relative to <paramref name="projectDirectory"/> when
    /// known) and optional Dockerfile with the same rules as <see cref="ValidateAndNormalize"/>,
    /// returning best-effort normalized model paths plus any path diagnostics instead of throwing.
    /// </summary>
    public static ImageBuildPathValidation ResolveBuildPaths(
        string? rawContext,
        string? rawDockerfile = null,
        string? projectDirectory = null)
    {
        var issues = new List<ImageBuildPathIssue>();
        var contextPath = ResolveContextPath(rawContext, projectDirectory, issues);
        var contextValid = issues.Count == 0;
        var dockerfile = rawDockerfile;

        if (!string.IsNullOrWhiteSpace(rawDockerfile))
        {
            if (contextValid)
            {
                try
                {
                    dockerfile = ResolveDockerfilePath(rawDockerfile, contextPath);
                }
                catch (ImageBuildValidationException ex)
                {
                    issues.Add(new ImageBuildPathIssue("build.dockerfile", ex.Message));
                    dockerfile = TryResolveDockerfilePath(rawDockerfile, contextPath);
                }
            }
            else
            {
                dockerfile = TryResolveDockerfilePath(rawDockerfile, contextPath);
            }
        }
        else
        {
            dockerfile = null;
        }

        return new ImageBuildPathValidation(contextPath, dockerfile, issues);
    }

    private static string ResolveContextPath(
        string? rawContext,
        string? projectDirectory,
        List<ImageBuildPathIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(rawContext))
        {
            issues.Add(new ImageBuildPathIssue("build.context", "A build context path is required."));
            return rawContext ?? string.Empty;
        }

        try
        {
            if (IsStdin(rawContext))
                throw new ImageBuildValidationException("The build context cannot be '-' because stdin builds are not supported.");
            RejectControlCharacters(rawContext, "build context path");
            RejectDevicePath(rawContext, "build context path");
        }
        catch (ImageBuildValidationException ex)
        {
            issues.Add(new ImageBuildPathIssue("build.context", ex.Message));
            return rawContext;
        }

        string candidate;
        if (Path.IsPathFullyQualified(rawContext))
        {
            candidate = rawContext;
        }
        else if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            issues.Add(new ImageBuildPathIssue(
                "build.context",
                "The relative build context cannot be resolved because no Compose project directory is known."));
            return rawContext;
        }
        else
        {
            try
            {
                candidate = Path.GetFullPath(rawContext, projectDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                issues.Add(new ImageBuildPathIssue(
                    "build.context",
                    "The build context path is not a valid filesystem path."));
                return rawContext;
            }
        }

        try
        {
            return NormalizeContextPath(candidate);
        }
        catch (ImageBuildValidationException ex)
        {
            issues.Add(new ImageBuildPathIssue("build.context", ex.Message));
            return candidate;
        }
    }

    private static string NormalizeContextPath(string rawContext)
    {
        if (string.IsNullOrWhiteSpace(rawContext))
            throw new ImageBuildValidationException("A build context path is required.");
        if (IsStdin(rawContext))
            throw new ImageBuildValidationException("The build context cannot be '-' because stdin builds are not supported.");
        RejectControlCharacters(rawContext, "build context path");
        RejectDevicePath(rawContext, "build context path");
        if (!Path.IsPathFullyQualified(rawContext))
            throw new ImageBuildValidationException("The build context path must be a fully qualified directory path.");

        string contextPath;
        try
        {
            contextPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawContext));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ImageBuildValidationException("The build context path is not a valid filesystem path.");
        }

        if (!Directory.Exists(contextPath))
            throw new ImageBuildValidationException("The build context path must be an existing directory.");

        return contextPath;
    }

    private static string? ResolveDockerfilePath(string? rawDockerfile, string contextPath)
    {
        if (string.IsNullOrWhiteSpace(rawDockerfile))
            return null;

        if (IsStdin(rawDockerfile))
            throw new ImageBuildValidationException("The Dockerfile cannot be '-' because stdin Dockerfiles are not supported.");
        RejectControlCharacters(rawDockerfile, "Dockerfile path");
        RejectDevicePath(rawDockerfile, "Dockerfile path");

        string resolvedDockerfile;
        try
        {
            resolvedDockerfile = Path.IsPathFullyQualified(rawDockerfile)
                ? Path.GetFullPath(rawDockerfile)
                : Path.GetFullPath(rawDockerfile, contextPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ImageBuildValidationException("The Dockerfile path is not a valid filesystem path.");
        }

        if (!File.Exists(resolvedDockerfile))
            throw new ImageBuildValidationException("The Dockerfile must resolve to an existing file.");

        return resolvedDockerfile;
    }

    private static string TryResolveDockerfilePath(string rawDockerfile, string contextPath)
    {
        if (IsStdin(rawDockerfile))
            return rawDockerfile;

        try
        {
            if (Path.IsPathFullyQualified(rawDockerfile))
                return Path.GetFullPath(rawDockerfile);
            if (!Path.IsPathFullyQualified(contextPath))
                return rawDockerfile;
            return Path.GetFullPath(rawDockerfile, contextPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return rawDockerfile;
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

    private static bool IsStdin(string path) =>
        string.Equals(path.Trim(), "-", StringComparison.Ordinal);

    private static void RejectControlCharacters(string path, string description)
    {
        if (path.Any(char.IsControl))
            throw new ImageBuildValidationException($"The {description} must not contain control characters.");
    }

    private static void RejectDevicePath(string path, string description)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || path.StartsWith("//?/", StringComparison.Ordinal)
            || path.StartsWith("//./", StringComparison.Ordinal))
        {
            throw new ImageBuildValidationException($"The {description} must not use a device namespace path.");
        }
    }
}
