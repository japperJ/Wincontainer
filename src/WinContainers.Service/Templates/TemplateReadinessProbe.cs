using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using WinContainers.Runtime;

namespace WinContainers.Service.Templates;

/// <summary>
/// The three terminal states of a Readiness Check. A check reports <c>passed</c> or
/// <c>failed</c> from evidence, and <c>unavailable</c> when it could not obtain evidence at all.
/// </summary>
public static class TemplateReadinessOutcomes
{
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Unavailable = "unavailable";
}

/// <summary>Machine-readable reasons behind a non-passing Readiness Check.</summary>
public static class TemplateReadinessReasons
{
    public const string UnsupportedKind = "unsupported_readiness_kind";
    public const string NoPortMapping = "no_port_mapping";
    public const string ConnectionRefused = "connection_refused";
    public const string Unreachable = "unreachable";
    public const string Timeout = "readiness_timeout";
    public const string HttpStatusMismatch = "http_status_mismatch";
    public const string ContainerExited = "container_exited";
    public const string ContainerMissing = "container_missing";
    public const string RuntimeUnavailable = "runtime_unavailable";
}

/// <summary>Tunables for the bounded Readiness Check.</summary>
public sealed class TemplateReadinessOptions
{
    /// <summary>Hard ceiling for one check, including the stable-running observation window.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long a container must stay running before <c>stable-running</c> passes.</summary>
    public TimeSpan StableRunningObservation { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the observation window is re-sampled.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>The recorded outcome of one Readiness Check. Never contains a secret value.</summary>
/// <param name="ContainerStableRunning">
/// Whether the container was observed up and staying up. A connection check cannot be meaningful
/// before this is true, and an installation is never reported as a success without it.
/// </param>
public sealed record TemplateReadinessResult(
    string Kind,
    string Outcome,
    bool Ready,
    string? Reason,
    int? Port,
    int? HostPort,
    string? Path,
    int? ExpectedStatus,
    int? ObservedStatus,
    string Detail,
    bool ContainerStableRunning);

/// <summary>How the check obtained (or failed to obtain) evidence about a declared endpoint.</summary>
public enum TemplateReadinessTransportStatus
{
    Responded,
    Refused,
    Unreachable,
}

public sealed record TemplateReadinessTransportResult(
    TemplateReadinessTransportStatus Status,
    int? StatusCode,
    string? Detail)
{
    public static TemplateReadinessTransportResult Responded(int? statusCode = null) =>
        new(TemplateReadinessTransportStatus.Responded, statusCode, null);

    public static TemplateReadinessTransportResult Refused(string? detail) =>
        new(TemplateReadinessTransportStatus.Refused, null, detail);

    public static TemplateReadinessTransportResult Unreachable(string? detail) =>
        new(TemplateReadinessTransportStatus.Unreachable, null, detail);
}

/// <summary>
/// The only I/O a Readiness Check performs. Injected so a check never needs a real network in tests.
/// </summary>
public interface ITemplateReadinessTransport
{
    Task<TemplateReadinessTransportResult> ConnectAsync(string host, int port, CancellationToken ct);

    Task<TemplateReadinessTransportResult> GetAsync(Uri uri, CancellationToken ct);
}

/// <summary>Bounded waiting, injected so tests never sleep.</summary>
public interface ITemplateReadinessScheduler
{
    Task DelayAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class TaskDelayReadinessScheduler(TimeProvider timeProvider) : ITemplateReadinessScheduler
{
    public Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, timeProvider, ct);
}

/// <summary>
/// Evaluates the Readiness Check a Template Installation declared: a predefined, non-executable
/// condition that verifies whether the installed container is ready for its intended use.
/// </summary>
public interface ITemplateReadinessProbe
{
    Task<TemplateReadinessResult> ProbeAsync(TemplateInstallPreview preview, CancellationToken ct);
}

public sealed class TemplateReadinessProbe(
    IWslcDriver driver,
    ITemplateReadinessTransport transport,
    ITemplateReadinessScheduler scheduler,
    TimeProvider timeProvider,
    TemplateReadinessOptions? options = null) : ITemplateReadinessProbe
{
    /// <summary>Containers published by a Template Installation are reachable on loopback only.</summary>
    public const string LoopbackHost = "127.0.0.1";

    private const string StableRunningKind = "stable-running";
    private const string TcpKind = "tcp";
    private const string HttpKind = "http";

    private readonly TemplateReadinessOptions _options = options ?? new TemplateReadinessOptions();

    public async Task<TemplateReadinessResult> ProbeAsync(TemplateInstallPreview preview, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var readiness = preview.Readiness;
        var kind = readiness.Kind?.Trim() ?? string.Empty;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_options.Timeout);

        try
        {
            return kind switch
            {
                StableRunningKind => await CheckStableRunningAsync(preview, readiness, deadline.Token),
                TcpKind => await CheckTcpAsync(preview, readiness, deadline.Token),
                HttpKind => await CheckHttpAsync(preview, readiness, deadline.Token),
                _ => Result(
                    readiness,
                    TemplateReadinessOutcomes.Failed,
                    TemplateReadinessReasons.UnsupportedKind,
                    $"Readiness kind '{kind}' is not one of {StableRunningKind}, {TcpKind} or {HttpKind}; the check was not run."),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result(
                readiness,
                TemplateReadinessOutcomes.Failed,
                TemplateReadinessReasons.Timeout,
                $"The Readiness Check did not finish within {_options.Timeout.TotalSeconds:0.###} seconds.");
        }
    }

    private async Task<TemplateReadinessResult> CheckStableRunningAsync(
        TemplateInstallPreview preview,
        TemplateInstallPreviewReadiness readiness,
        CancellationToken ct)
    {
        var containerName = preview.Service.ContainerName;
        var observation = _options.StableRunningObservation;
        var deadlineAt = timeProvider.GetUtcNow() + observation;

        // A clock that never advances (or a runtime that never answers) must not loop forever.
        var maxObservations = (int)Math.Ceiling(observation / _options.PollInterval) + 2;
        var observations = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            observations++;

            string listing;
            try
            {
                listing = await driver.GetContainersAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Unavailable,
                    TemplateReadinessReasons.RuntimeUnavailable,
                    $"The container listing could not be read: {exception.Message}");
            }

            if (!TemplateRuntimeListing.IsParseable(listing))
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Unavailable,
                    TemplateReadinessReasons.RuntimeUnavailable,
                    "The runtime container listing could not be read.");
            }

            var container = WslcContainerParser.ParseContainers(listing)
                .FirstOrDefault(entry => string.Equals(entry.Name, containerName, StringComparison.OrdinalIgnoreCase));

            if (container is null)
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Failed,
                    TemplateReadinessReasons.ContainerMissing,
                    $"Container '{containerName}' was not listed by the runtime.");
            }

            if (!WslcContainerParser.IsRunningStatus(container.Status))
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Failed,
                    TemplateReadinessReasons.ContainerExited,
                    $"Container '{containerName}' is not running: {container.Status}.");
            }

            if (timeProvider.GetUtcNow() - deadlineAt >= TimeSpan.Zero)
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Passed,
                    reason: null,
                    $"Container '{containerName}' stayed running for {observation.TotalSeconds:0.###} seconds.",
                    stableRunning: true);
            }

            if (observations >= maxObservations)
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Failed,
                    TemplateReadinessReasons.Timeout,
                    $"Container '{containerName}' could not be observed for the full {observation.TotalSeconds:0.###} second window.");
            }

            await scheduler.DelayAsync(_options.PollInterval, ct);
        }
    }

    private async Task<TemplateReadinessResult> CheckTcpAsync(
        TemplateInstallPreview preview,
        TemplateInstallPreviewReadiness readiness,
        CancellationToken ct)
    {
        var gate = await WaitForStableRunningAsync(preview, readiness, ct);
        if (gate is not null)
            return gate;

        var hostPort = ResolveHostPort(preview, readiness.Port, "tcp");
        if (hostPort is null)
        {
            return Result(
                readiness,
                TemplateReadinessOutcomes.Unavailable,
                TemplateReadinessReasons.NoPortMapping,
                $"Container port {readiness.Port?.ToString() ?? "(none)"} has no published host port, so nothing can be reached.",
                stableRunning: true);
        }

        var attempts = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            attempts++;

            var connection = await transport.ConnectAsync(LoopbackHost, hostPort.Value, ct);
            switch (connection.Status)
            {
                case TemplateReadinessTransportStatus.Responded:
                    return Result(
                        readiness,
                        TemplateReadinessOutcomes.Passed,
                        reason: null,
                        $"Accepted a TCP connection on {LoopbackHost}:{hostPort} after {Attempts(attempts)}.",
                        hostPort: hostPort,
                        stableRunning: true);

                // A container that is still starting its listener refuses connections: that is
                // evidence the check will succeed, so it is retried, not treated as terminal.
                case TemplateReadinessTransportStatus.Refused:
                    if (BudgetExhausted(attempts))
                    {
                        return Result(
                            readiness,
                            TemplateReadinessOutcomes.Failed,
                            TemplateReadinessReasons.ConnectionRefused,
                            $"The connection to {LoopbackHost}:{hostPort} was still refused after {Attempts(attempts)}: {connection.Detail}",
                            hostPort: hostPort,
                            stableRunning: true);
                    }

                    await scheduler.DelayAsync(_options.PollInterval, ct);
                    break;

                default:
                    return Result(
                        readiness,
                        TemplateReadinessOutcomes.Unavailable,
                        TemplateReadinessReasons.Unreachable,
                        $"{LoopbackHost}:{hostPort} could not be reached: {connection.Detail}",
                        hostPort: hostPort,
                        stableRunning: true);
            }
        }
    }

    private async Task<TemplateReadinessResult> CheckHttpAsync(
        TemplateInstallPreview preview,
        TemplateInstallPreviewReadiness readiness,
        CancellationToken ct)
    {
        var gate = await WaitForStableRunningAsync(preview, readiness, ct);
        if (gate is not null)
            return gate;

        var hostPort = ResolveHostPort(preview, readiness.Port, "tcp");
        if (hostPort is null)
        {
            return Result(
                readiness,
                TemplateReadinessOutcomes.Unavailable,
                TemplateReadinessReasons.NoPortMapping,
                $"Container port {readiness.Port?.ToString() ?? "(none)"} has no published host port, so nothing can be reached.",
                stableRunning: true);
        }

        var path = string.IsNullOrWhiteSpace(readiness.Path) ? "/" : readiness.Path!;
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        var uri = new UriBuilder("http", LoopbackHost, hostPort.Value, path).Uri;

        var attempts = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            attempts++;

            var response = await transport.GetAsync(uri, ct);

            if (response.Status == TemplateReadinessTransportStatus.Refused)
            {
                if (BudgetExhausted(attempts))
                {
                    return Result(
                        readiness,
                        TemplateReadinessOutcomes.Failed,
                        TemplateReadinessReasons.ConnectionRefused,
                        $"The request to {uri} was still refused after {Attempts(attempts)}: {response.Detail}",
                        hostPort: hostPort,
                        stableRunning: true);
                }

                await scheduler.DelayAsync(_options.PollInterval, ct);
                continue;
            }

            if (response.Status == TemplateReadinessTransportStatus.Unreachable)
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Unavailable,
                    TemplateReadinessReasons.Unreachable,
                    $"{uri} could not be reached: {response.Detail}",
                    hostPort: hostPort,
                    stableRunning: true);
            }

            var observed = response.StatusCode;
            if (readiness.ExpectedStatus is { } expected)
            {
                if (observed == expected)
                {
                    return Result(
                        readiness,
                        TemplateReadinessOutcomes.Passed,
                        reason: null,
                        $"{uri} answered {observed} after {Attempts(attempts)}.",
                        hostPort: hostPort,
                        observedStatus: observed,
                        stableRunning: true);
                }

                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Failed,
                    TemplateReadinessReasons.HttpStatusMismatch,
                    $"{uri} answered {observed?.ToString() ?? "(no status)"} instead of the declared {expected}.",
                    hostPort: hostPort,
                    observedStatus: observed,
                    stableRunning: true);
            }

            if (observed is >= 200 and < 400)
            {
                return Result(
                    readiness,
                    TemplateReadinessOutcomes.Passed,
                    reason: null,
                    $"{uri} answered {observed} after {Attempts(attempts)}.",
                    hostPort: hostPort,
                    observedStatus: observed,
                    stableRunning: true);
            }

            return Result(
                readiness,
                TemplateReadinessOutcomes.Failed,
                TemplateReadinessReasons.HttpStatusMismatch,
                $"{uri} answered {observed?.ToString() ?? "(no status)"} and no expected status was declared.",
                hostPort: hostPort,
                observedStatus: observed,
                stableRunning: true);
        }
    }

    /// <summary>
    /// A connection check is only meaningful once the container is up: a container that exited will
    /// never accept a connection, and waiting on one that is still starting is what the retry loop is for.
    /// </summary>
    private async Task<TemplateReadinessResult?> WaitForStableRunningAsync(
        TemplateInstallPreview preview,
        TemplateInstallPreviewReadiness readiness,
        CancellationToken ct)
    {
        var observation = await CheckStableRunningAsync(preview, readiness, ct);
        return observation.Outcome == TemplateReadinessOutcomes.Passed ? null : observation;
    }

    private string Attempts(int attempts) => attempts == 1
        ? "one attempt"
        : string.Create(CultureInfo.InvariantCulture, $"{attempts} attempts within {_options.Timeout.TotalSeconds:0.###} seconds");

    /// <summary>
    /// Retries are bounded by the declared ceiling. The attempt count is a guard for a scheduler
    /// that never advances the clock, so a check can never spin forever.
    /// </summary>
    private bool BudgetExhausted(int attempts) =>
        attempts >= (int)Math.Ceiling(_options.Timeout / _options.PollInterval) + 2;

    private static int? ResolveHostPort(TemplateInstallPreview preview, int? containerPort, string protocol)
    {
        if (containerPort is not { } port)
        {
            return null;
        }

        return preview.Service.Ports
            .FirstOrDefault(mapping =>
                mapping.Container == port &&
                string.Equals(mapping.Protocol, protocol, StringComparison.OrdinalIgnoreCase))
            ?.HostPort;
    }

    private static TemplateReadinessResult Result(
        TemplateInstallPreviewReadiness readiness,
        string outcome,
        string? reason,
        string detail,
        int? hostPort = null,
        int? observedStatus = null,
        bool stableRunning = false) => new(
            readiness.Kind,
            outcome,
            outcome == TemplateReadinessOutcomes.Passed,
            reason,
            readiness.Port,
            hostPort,
            readiness.Path,
            readiness.ExpectedStatus,
            observedStatus,
            detail,
            stableRunning);
}

/// <summary>Touches the network for real: used by the host, never by tests.</summary>
public sealed class LoopbackReadinessTransport(ILogger<LoopbackReadinessTransport>? logger = null) : ITemplateReadinessTransport
{
    public async Task<TemplateReadinessTransportResult> ConnectAsync(string host, int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, ct);
            return TemplateReadinessTransportResult.Responded();
        }
        catch (SocketException exception)
        {
            logger?.LogDebug("Readiness TCP connect to {Host}:{Port} failed: {Error}", host, port, exception.SocketErrorCode);
            return exception.SocketErrorCode == SocketError.ConnectionRefused
                ? TemplateReadinessTransportResult.Refused(exception.Message)
                : TemplateReadinessTransportResult.Unreachable(exception.Message);
        }
    }

    public async Task<TemplateReadinessTransportResult> GetAsync(Uri uri, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            AllowAutoRedirect = false,
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            return TemplateReadinessTransportResult.Responded((int)response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            logger?.LogDebug("Readiness HTTP request to {Uri} failed: {Message}", uri, exception.Message);
            return exception.InnerException is SocketException socket &&
                   socket.SocketErrorCode == SocketError.ConnectionRefused
                ? TemplateReadinessTransportResult.Refused(exception.Message)
                : TemplateReadinessTransportResult.Unreachable(exception.Message);
        }
    }
}
