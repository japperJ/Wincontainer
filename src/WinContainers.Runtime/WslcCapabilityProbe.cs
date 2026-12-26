using System.Text.RegularExpressions;
using WinContainers.Core;

namespace WinContainers.Runtime;

/// <summary>
/// Parses <c>wslc --version</c> and typed <c>--help</c> output into <see cref="WslcCapabilities"/>.
/// Missing help output or failed commands fail closed instead of assuming support.
/// </summary>
public static class WslcCapabilityProbe
{
    /// <summary>
    /// Flags <c>WslcCommands.ImageBuild</c> can emit. Image Build support is reported only when
    /// the installed <c>image build --help</c> advertises every one so Compose and direct builds
    /// fail explicitly instead of invoking an unsupported option.
    /// </summary>
    public static readonly IReadOnlyList<string> ImageBuildRequiredFlags =
    [
        "--file",
        "--tag",
        "--build-arg",
        "--target",
        "--label",
        "--no-cache",
        "--pull"
    ];

    public static WslcCapabilities Parse(
        string? versionOutput,
        string? runHelp,
        string? networkCreateHelp,
        string? volumeCreateHelp,
        string? networkConnectHelp,
        string? stopHelp,
        string? imageBuildHelp,
        string? containerRestartHelp = null)
    {
        var parsedVersion = ParseVersion(versionOutput, out var normalizedVersion);
        var runHelpOk = LooksLikeHelp(runHelp);
        var networkCreateOk = LooksLikeHelp(networkCreateHelp);
        var volumeCreateOk = LooksLikeHelp(volumeCreateHelp);
        var networkConnectOk = LooksLikeHelp(networkConnectHelp);
        var stopHelpOk = LooksLikeHelp(stopHelp);
        var imageBuildOk = LooksLikeHelp(imageBuildHelp);
        var containerRestartOk = LooksLikeHelp(containerRestartHelp);

        var supported = new HashSet<string>(StringComparer.Ordinal);
        if (runHelpOk)
        {
            supported.Add(WslcCapabilityNames.ContainerRun);
            AddIfFlag(supported, runHelp, "--label", WslcCapabilityNames.Labels);
            AddIfFlag(supported, runHelp, "--publish", WslcCapabilityNames.Ports);
            AddIfFlag(supported, runHelp, "--volume", WslcCapabilityNames.Volumes);
            AddIfFlag(supported, runHelp, "--env", WslcCapabilityNames.Environment);
            AddIfFlag(supported, runHelp, "--network", WslcCapabilityNames.Network);
            AddIfFlag(supported, runHelp, "--name", WslcCapabilityNames.ContainerName);
            AddIfFlag(supported, runHelp, "--restart", WslcCapabilityNames.RestartPolicy);
            AddIfFlag(supported, runHelp, "--health-cmd", WslcCapabilityNames.Healthcheck);
            AddIfFlag(supported, runHelp, "--health-interval", WslcCapabilityNames.HealthcheckInterval);
            AddIfFlag(supported, runHelp, "--health-timeout", WslcCapabilityNames.HealthcheckTimeout);
            AddIfFlag(supported, runHelp, "--health-retries", WslcCapabilityNames.HealthcheckRetries);
            AddIfFlag(supported, runHelp, "--health-start-period", WslcCapabilityNames.HealthcheckStartPeriod);
            AddIfFlag(supported, runHelp, "--no-healthcheck", WslcCapabilityNames.HealthcheckDisable);
            AddIfFlag(supported, runHelp, "--tmpfs", WslcCapabilityNames.Tmpfs);
            AddIfFlag(supported, runHelp, "--dns", WslcCapabilityNames.Dns);
            AddIfFlag(supported, runHelp, "--dns-search", WslcCapabilityNames.DnsSearch);
            AddIfFlag(supported, runHelp, "--dns-option", WslcCapabilityNames.DnsOptions);
            AddIfFlag(supported, runHelp, "--network-alias", WslcCapabilityNames.NetworkAlias);
            AddIfFlag(supported, runHelp, "--add-host", WslcCapabilityNames.ExtraHosts);
            if (HasFlag(runHelp, "--cpus") && HasFlag(runHelp, "--memory"))
                supported.Add(WslcCapabilityNames.ResourceLimits);
            AddIfFlag(supported, runHelp, "--pids-limit", WslcCapabilityNames.PidsLimit);
        }

        if (networkCreateOk)
        {
            supported.Add(WslcCapabilityNames.NetworkCreate);
            AddIfFlag(supported, networkCreateHelp, "--label", WslcCapabilityNames.NetworkLabels);
        }

        if (volumeCreateOk)
        {
            supported.Add(WslcCapabilityNames.VolumeCreate);
            AddIfFlag(supported, volumeCreateHelp, "--label", WslcCapabilityNames.VolumeLabels);
        }

        if (networkConnectOk)
            supported.Add(WslcCapabilityNames.NetworkConnect);

        if (containerRestartOk)
            supported.Add(WslcCapabilityNames.ContainerRestart);

        if (runHelpOk && HasFlag(runHelp, "--stop-signal")
            && stopHelpOk && HasFlag(stopHelp, "--signal"))
        {
            supported.Add(WslcCapabilityNames.StopSignal);
        }

        if (runHelpOk && HasFlag(runHelp, "--stop-timeout")
            && stopHelpOk && HasFlag(stopHelp, "--time"))
        {
            supported.Add(WslcCapabilityNames.StopTimeout);
        }

        if (imageBuildOk && ImageBuildRequiredFlags.All(flag => HasFlag(imageBuildHelp, flag)))
            supported.Add(WslcCapabilityNames.ImageBuild);

        var supportedList = WslcCapabilityNames.All.Where(supported.Contains).ToList();
        var missingList = WslcCapabilityNames.All.Where(name => !supported.Contains(name)).ToList();

        return new WslcCapabilities
        {
            Version = normalizedVersion,
            ParsedVersion = parsedVersion,
            ProbeSucceeded = runHelpOk,
            MeetsMinimumVersion = runHelpOk && WslVersionParser.IsSupported(parsedVersion),
            SupportedCapabilities = supportedList,
            MissingCapabilities = missingList
        };
    }

    private static Version? ParseVersion(string? output, out string normalized)
    {
        normalized = "unknown";
        if (string.IsNullOrWhiteSpace(output) || LooksLikeError(output))
            return null;

        var formatted = WslcVersionFormatter.Format(output);
        if (Version.TryParse(formatted, out var parsed))
        {
            normalized = parsed.ToString();
            return parsed;
        }

        return null;
    }

    private static bool LooksLikeHelp(string? output)
    {
        if (string.IsNullOrWhiteSpace(output) || LooksLikeError(output))
            return false;

        return output.Contains("Usage:", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Options:", StringComparison.OrdinalIgnoreCase)
            || output.Contains("--help", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeError(string output)
    {
        var trimmed = output.TrimStart();
        return trimmed.StartsWith("wslc error (", StringComparison.Ordinal)
            || trimmed.StartsWith("Validation error:", StringComparison.Ordinal)
            || trimmed.StartsWith("Error:", StringComparison.Ordinal)
            || trimmed.StartsWith("Error response", StringComparison.Ordinal);
    }

    private static bool HasFlag(string? help, string flag)
    {
        if (string.IsNullOrEmpty(help))
            return false;

        return Regex.IsMatch(
            help,
            $@"(?<![\w-]){Regex.Escape(flag)}(?![\w-])",
            RegexOptions.CultureInvariant);
    }

    private static void AddIfFlag(HashSet<string> supported, string? help, string flag, string capability)
    {
        if (HasFlag(help, flag))
            supported.Add(capability);
    }
}
