using FluentAssertions;
using WinContainers.Runtime;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Exercises the Readiness Check seam: a predefined, non-executable condition evaluated against a
/// running container. Every check is closed-set, bounded and evidence-based: it reports passed,
/// failed with a reason, or unavailable when it could not obtain evidence.
/// </summary>
public sealed class TemplateReadinessProbeTests
{
    private const string ContainerName = "postgres";

    private const string PinnedPostgresImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_ReportsPassedWhenTheDeclaredHostPortAcceptsAConnection()
    {
        var transport = new FakeReadinessTransport();
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Kind.Should().Be("tcp");
        result.Outcome.Should().Be(TemplateReadinessOutcomes.Passed);
        result.Ready.Should().BeTrue();
        result.Reason.Should().BeNull();
        result.Port.Should().Be(5432);
        result.HostPort.Should().Be(5433);
        transport.Connects.Should().Equal(("127.0.0.1", 5433));
    }

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_ReportsFailedWhenTheConnectionIsRefused()
    {
        var transport = new FakeReadinessTransport
        {
            ConnectResult = TemplateReadinessTransportResult.Refused("connection refused"),
        };
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.ConnectionRefused);
        result.Detail.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_ReportsUnavailableWhenNoHostPortWasMapped()
    {
        var transport = new FakeReadinessTransport();
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, hostPort: null)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Unavailable);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.NoPortMapping);
        transport.Connects.Should().BeEmpty();
    }

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_ReportsUnavailableWhenTheEndpointCannotBeReached()
    {
        var transport = new FakeReadinessTransport
        {
            ConnectResult = TemplateReadinessTransportResult.Unreachable("no route to host"),
        };
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Unavailable);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.Unreachable);
    }

    [Fact]
    public async Task ProbeAsync_WithAnUnknownKind_ReportsAFailureInsteadOfSkippingTheCheck()
    {
        var transport = new FakeReadinessTransport();
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("run-this-script", 5432, "/healthz", 200), Port(5432, 5433)),
            CancellationToken.None);

        result.Kind.Should().Be("run-this-script");
        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.UnsupportedKind);
        transport.Connects.Should().BeEmpty();
        transport.Gets.Should().BeEmpty();
    }

    [Fact]
    public async Task ProbeAsync_WhenTheTransportDoesNotAnswerWithinTheTimeout_ReportsAFailureInsteadOfHanging()
    {
        var transport = new FakeReadinessTransport
        {
            Throw = new OperationCanceledException("the readiness timeout elapsed"),
        };
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.Timeout);
    }

    [Fact]
    public async Task ProbeAsync_WhenTheCallerCancels_PropagatesTheCancellation()
    {
        var transport = new FakeReadinessTransport();
        var probe = Probe(transport);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = async () => await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ProbeAsync_WithHttpReadiness_ReportsPassedWhenTheDeclaredStatusIsObserved()
    {
        var transport = new FakeReadinessTransport
        {
            GetResult = TemplateReadinessTransportResult.Responded(200),
        };
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("http", 8080, "/healthz", 200), Port(8080, 8081)),
            CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Passed);
        result.Ready.Should().BeTrue();
        result.HostPort.Should().Be(8081);
        result.ObservedStatus.Should().Be(200);
        transport.Gets.Should().Equal(new Uri("http://127.0.0.1:8081/healthz"));
    }

    [Fact]
    public async Task ProbeAsync_WithHttpReadiness_ReportsFailedWhenTheObservedStatusDiffers()
    {
        var transport = new FakeReadinessTransport
        {
            GetResult = TemplateReadinessTransportResult.Responded(503),
        };
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("http", 8080, "/healthz", 200), Port(8080, 8081)),
            CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.HttpStatusMismatch);
        result.ObservedStatus.Should().Be(503);
        result.Detail.Should().Contain("503");
    }

    [Fact]
    public async Task ProbeAsync_WithHttpReadiness_ReportsFailedWhenNoExpectedStatusIsDeclaredAndTheStatusIsNotSuccessful()
    {
        var transport = new FakeReadinessTransport
        {
            GetResult = TemplateReadinessTransportResult.Responded(404),
        };
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("http", 8080, "/", null), Port(8080, 8081)),
            CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Reason.Should().Be(TemplateReadinessReasons.HttpStatusMismatch);
    }

    [Fact]
    public async Task ProbeAsync_WithHttpReadiness_ReportsUnavailableWhenNoHostPortWasMapped()
    {
        var transport = new FakeReadinessTransport();
        var probe = Probe(transport);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("http", 8080, "/healthz", 200), Port(8080, hostPort: null)),
            CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Unavailable);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.NoPortMapping);
        transport.Gets.Should().BeEmpty();
    }

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_RetriesARefusedConnectionUntilTheEndpointAccepts()
    {
        var clock = new TestClock();
        var transport = new FakeReadinessTransport();
        transport.ConnectSequence.Enqueue(TemplateReadinessTransportResult.Refused("connection refused"));
        transport.ConnectSequence.Enqueue(TemplateReadinessTransportResult.Refused("connection refused"));
        transport.ConnectSequence.Enqueue(TemplateReadinessTransportResult.Responded());
        var probe = Probe(transport, clock: clock);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Passed);
        result.Ready.Should().BeTrue();
        result.ContainerStableRunning.Should().BeTrue();
        transport.Connects.Should().HaveCount(3);
    }

    [Fact]
    public async Task ProbeAsync_WithHttpReadiness_RetriesUntilTheDeclaredStatusIsObserved()
    {
        var clock = new TestClock();
        var transport = new FakeReadinessTransport();
        transport.GetSequence.Enqueue(TemplateReadinessTransportResult.Responded(503));
        transport.GetSequence.Enqueue(TemplateReadinessTransportResult.Responded(503));
        transport.GetSequence.Enqueue(TemplateReadinessTransportResult.Responded(200));
        var probe = Probe(transport, clock: clock);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("http", 8080, "/healthz", 200), Port(8080, 8081)),
            CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Passed);
        result.ObservedStatus.Should().Be(200);
        transport.Gets.Should().HaveCount(3);
    }

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_KeepsRetryingAPersistentRefusalUntilTheDeadline()
    {
        var clock = new TestClock();
        var transport = new FakeReadinessTransport
        {
            ConnectResult = TemplateReadinessTransportResult.Refused("connection refused"),
        };
        var probe = Probe(transport, clock: clock);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Reason.Should().Be(TemplateReadinessReasons.ConnectionRefused);
        transport.Connects.Should().HaveCountGreaterThan(1);
        result.Detail.Should().Contain("attempt");
    }

    [Fact]
    public async Task ProbeAsync_WithTcpReadiness_WaitsForStableRunningBeforeConnecting()
    {
        var clock = new TestClock();
        var driver = new StubDriver { Containers = Listing("Exited (1) 2 seconds ago") };
        var transport = new FakeReadinessTransport();
        var probe = Probe(transport, driver, clock);

        var result = await probe.ProbeAsync(Preview(Tcp(5432), Port(5432, 5433)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Reason.Should().Be(TemplateReadinessReasons.ContainerExited);
        result.ContainerStableRunning.Should().BeFalse();
        transport.Connects.Should().BeEmpty();
    }

    [Fact]
    public async Task ProbeAsync_WithStableRunning_MarksTheObservationWhenTheContainerStaysUpForTheWindow()
    {
        var clock = new TestClock();
        var probe = Probe(new FakeReadinessTransport(), clock: clock);

        var result = await probe.ProbeAsync(
            Preview(new TemplateInstallPreviewReadiness("stable-running", null, null, null)),
            CancellationToken.None);

        result.ContainerStableRunning.Should().BeTrue();
    }

    [Fact]
    public async Task ProbeAsync_WithStableRunning_ReportsPassedWhenTheContainerStaysUpForTheObservationWindow()
    {
        var clock = new TestClock();
        var driver = new StubDriver();
        var probe = Probe(new FakeReadinessTransport(), driver, clock, new ImmediateReadinessScheduler(clock.Advance));

        var result = await probe.ProbeAsync(Preview(new TemplateInstallPreviewReadiness("stable-running", null, null, null)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Passed);
        result.Ready.Should().BeTrue();
        result.Detail.Should().Contain(ContainerName);
        driver.ContainerQueries.Should().HaveCountGreaterThan(1);
    }

    [Fact]
    public async Task ProbeAsync_WithStableRunning_ReportsFailedWhenTheContainerExitsDuringTheWindow()
    {
        var clock = new TestClock();
        var driver = new StubDriver { Containers = Listing("Exited (1) 2 seconds ago") };
        var probe = Probe(new FakeReadinessTransport(), driver, clock, new ImmediateReadinessScheduler(clock.Advance));

        var result = await probe.ProbeAsync(Preview(new TemplateInstallPreviewReadiness("stable-running", null, null, null)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.ContainerExited);
        result.Detail.Should().Contain("Exited");
    }

    [Fact]
    public async Task ProbeAsync_WithStableRunning_ReportsFailedWhenTheContainerIsMissing()
    {
        var clock = new TestClock();
        var driver = new StubDriver { Containers = "[]" };
        var probe = Probe(new FakeReadinessTransport(), driver, clock, new ImmediateReadinessScheduler(clock.Advance));

        var result = await probe.ProbeAsync(Preview(new TemplateInstallPreviewReadiness("stable-running", null, null, null)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.ContainerMissing);
    }

    [Fact]
    public async Task ProbeAsync_WithStableRunning_ReportsUnavailableWhenTheRuntimeListingCannotBeRead()
    {
        var clock = new TestClock();
        var driver = new StubDriver { Containers = "wslc error (exit 1): cannot connect to the runtime" };
        var probe = Probe(new FakeReadinessTransport(), driver, clock, new ImmediateReadinessScheduler(clock.Advance));

        var result = await probe.ProbeAsync(Preview(new TemplateInstallPreviewReadiness("stable-running", null, null, null)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Unavailable);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.RuntimeUnavailable);
    }

    [Fact]
    public async Task ProbeAsync_WithStableRunning_ReportsAFailureWhenTheObservationWindowCannotBeCompleted()
    {
        var clock = new TestClock();
        var driver = new StubDriver();
        // A clock that never moves must still bound the check instead of looping forever.
        var probe = Probe(
            new FakeReadinessTransport(),
            driver,
            clock,
            new ImmediateReadinessScheduler(advance: null));

        var result = await probe.ProbeAsync(Preview(new TemplateInstallPreviewReadiness("stable-running", null, null, null)), CancellationToken.None);

        result.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Ready.Should().BeFalse();
        result.Reason.Should().Be(TemplateReadinessReasons.Timeout);
    }

    [Fact]
    public void RedactInspect_RemovesEnvironmentValuesAndKeepsTheirNames()
    {
        var redacted = TemplateInstallRedaction.RedactInspect(
            """{"Id":"postgres","Config":{"Env":["POSTGRES_PASSWORD=unit-install-secret-do-not-leak"],"Image":"postgres:16"}}""");

        redacted.Should().NotContain("unit-install-secret-do-not-leak");
        redacted.Should().Contain("POSTGRES_PASSWORD");
        redacted.Should().Contain("postgres:16");
    }

    [Fact]
    public void RedactSecrets_RemovesEverySecretValueFromArbitraryText()
    {
        var redacted = TemplateInstallRedaction.RedactSecrets(
            "log line: password is unit-install-secret-do-not-leak and again unit-install-secret-do-not-leak",
            ["unit-install-secret-do-not-leak"]);

        redacted.Should().NotContain("unit-install-secret-do-not-leak");
    }

    private static TemplateReadinessProbe Probe(
        FakeReadinessTransport transport,
        StubDriver? driver = null,
        TestClock? clock = null,
        ITemplateReadinessScheduler? scheduler = null)
    {
        var time = clock ?? new TestClock();
        return new TemplateReadinessProbe(
            driver ?? new StubDriver(),
            transport,
            scheduler ?? new ImmediateReadinessScheduler(time.Advance),
            time,
            new TemplateReadinessOptions
            {
                Timeout = TimeSpan.FromSeconds(5),
                StableRunningObservation = TimeSpan.FromSeconds(2),
                PollInterval = TimeSpan.FromMilliseconds(250),
            });
    }

    private static TemplateInstallPreviewReadiness Tcp(int port) => new("tcp", port, null, null);

    private static TemplateInstallPreviewPort Port(int container, int? hostPort) => new(container, "tcp", hostPort);

    private static TemplateInstallPreview Preview(
        TemplateInstallPreviewReadiness readiness,
        params TemplateInstallPreviewPort[] ports)
    {
        var now = DateTimeOffset.Parse("2026-12-11T12:00:00+00:00");
        return new TemplateInstallPreview(
            "preview-1",
            now,
            now.AddMinutes(10),
            "postgres",
            new TemplateInstallPreviewCatalog("wincontainer.first-party.test", "revision-test-1"),
            1,
            PinnedPostgresImage,
            "sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a",
            new TemplateInstallPreviewService("db", ContainerName, ports, []),
            [],
            [],
            readiness,
            []);
    }

    private static string Listing(string status) =>
        $$"""[{"ID":"postgres","Names":"{{ContainerName}}","Image":"postgres:16","Status":"{{status}}","Ports":"127.0.0.1:5433->5432/tcp"}]""";

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-11T12:00:00+00:00");

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    /// <summary>
    /// Stands in for the WSLC driver. Every mutating call throws, so a Readiness Check that tried to
    /// run a command or change a container would fail the test rather than silently pass.
    /// </summary>
    private sealed class StubDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        public string Containers { get; set; } = Listing("Up 30 seconds");

        public List<string> ContainerQueries { get; } = [];

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            ContainerQueries.Add(Containers);
            return Task.FromResult(Containers);
        }

        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");

        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult(string.Empty);

        public Task<bool> IsAvailableAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetVersionAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());

        public Task<string> StartContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> StopContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<WinContainers.Core.ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> GetImagesAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> PullImageAsync(string image, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectImageAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetVolumesAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetNetworksAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(
            string image,
            string? name = null,
            IEnumerable<string>? ports = null,
            IEnumerable<string>? volumes = null,
            IEnumerable<string>? env = null,
            CancellationToken ct = default,
            string? network = null,
            string? entrypoint = null,
            string? command = null) => throw new NotSupportedException();

        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

/// <summary>Records every connection attempt; never touches the network.</summary>
internal sealed class FakeReadinessTransport : ITemplateReadinessTransport
{
    public TemplateReadinessTransportResult ConnectResult { get; set; } = TemplateReadinessTransportResult.Responded();

    public TemplateReadinessTransportResult GetResult { get; set; } = TemplateReadinessTransportResult.Responded(200);

    /// <summary>Scripted per-attempt results; when exhausted the single result above is used.</summary>
    public Queue<TemplateReadinessTransportResult> ConnectSequence { get; } = new();

    public Queue<TemplateReadinessTransportResult> GetSequence { get; } = new();

    public Exception? Throw { get; set; }

    public List<(string Host, int Port)> Connects { get; } = [];

    public List<Uri> Gets { get; } = [];

    public Task<TemplateReadinessTransportResult> ConnectAsync(string host, int port, CancellationToken ct)
    {
        Connects.Add((host, port));
        if (Throw is { } exception)
        {
            return Task.FromException<TemplateReadinessTransportResult>(exception);
        }

        return Task.FromResult(ConnectSequence.Count > 0 ? ConnectSequence.Dequeue() : ConnectResult);
    }

    public Task<TemplateReadinessTransportResult> GetAsync(Uri uri, CancellationToken ct)
    {
        Gets.Add(uri);
        if (Throw is { } exception)
        {
            return Task.FromException<TemplateReadinessTransportResult>(exception);
        }

        return Task.FromResult(GetSequence.Count > 0 ? GetSequence.Dequeue() : GetResult);
    }
}

/// <summary>
/// Completes waits immediately. When it advances the clock it models the elapsed delay, so a bounded
/// observation window finishes without a real sleep.
/// </summary>
internal sealed class ImmediateReadinessScheduler(Action<TimeSpan>? advance) : ITemplateReadinessScheduler
{
    public int DelayCount { get; private set; }

    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        DelayCount++;
        advance?.Invoke(delay);
        return Task.CompletedTask;
    }
}

