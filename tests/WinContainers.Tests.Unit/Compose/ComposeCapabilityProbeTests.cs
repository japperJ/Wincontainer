using FluentAssertions;
using WinContainers.Core;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeCapabilityProbeTests
{
    private const string CurrentRunHelp = """
        Runs a container. By default, the container is started in the foreground; use --detach to run in the background.

        Usage:  wslc run [options] <image> [<command>] [<arguments>...]

        Options:
              --cpus                 Number of CPUs (e.g. 0.5, 1, 2.5)
              -d, --detach           Run container in background
              --dns                  Set custom DNS servers
              -e, --env              Set environment variables
              --health-cmd           Command to run to check health
              --health-interval      Time between running the check
              -l, --label            Set meta data on a container
              -m, --memory           Memory limit
              --name                 Assign a name to the container
              --network              Connect a container to a network
              --network-alias        Add network-scoped alias for the container
              -p, --publish          Publish a container's port(s) to the host
              --restart              Restart policy to apply when a container exits
              --stop-signal          Signal to stop a container
              --stop-timeout         Timeout (in seconds) to stop a container
              --tmpfs                Mount a tmpfs directory
              -v, --volume           Bind mount a volume
        """;

    private const string CurrentNetworkCreateHelp = """
        Creates a network.

        Usage:  wslc network create [options] <network-name>

        Options:
          -0  --driver   Network driver
          -l  --label    Set meta data on a network
        """;

    private const string CurrentVolumeCreateHelp = """
        Creates a volume.

        Usage:  wslc volume create [options] <volume-name>

        Options:
          -d  --driver   Volume driver
          -l  --label    Set meta data on a volume
        """;

    private const string CurrentNetworkConnectHelp = """
        Connects a container to a network.

        Usage:  wslc network connect [options] <network> <container>

        Options:
              --network-alias   Add network-scoped alias for the container
        """;

    private const string CurrentStopHelp = """
        Stops containers.

        Usage:  wslc container stop [options] <container-id>...

        Options:
          -s  --signal   Signal to send
          -t  --time     Seconds to wait before killing the container
        """;

    private const string CurrentRestartHelp = """
        Restarts one or more containers.

        Usage:  wslc container restart [options] <container-id>...

        Options:
          -s  --signal   Signal to send
          -t  --time     Seconds to wait before killing the container
        """;

    private const string CurrentImageBuildHelp = """
        Builds an image from a Dockerfile.

        Usage:  wslc image build [options] <path>

        Options:
              --build-arg   Set build-time variables
          -f, --file        Name of the Dockerfile
              --label       Set metadata for the image
              --no-cache    Do not use cache when building the image
              --pull        Always attempt to pull a newer version of the image
              --tag         Name and optionally a tag in the name:tag format
              --target      Set the target build stage to build
        """;

    private const string MinimalRunHelp = """
        Runs a container.

        Usage:  wslc run [options] <image> [<command>]

        Options:
              --name       Assign a name to the container
              --network    Connect a container to a network
          -p, --publish    Publish a container's port(s) to the host
              --label      Set meta data on a container
          -v, --volume     Bind mount a volume
          -e, --env        Set environment variables
        """;

    [Fact]
    public void Parse_CurrentEngineHelp_ReportsSupportedCapabilitiesWithoutRaisingFloor()
    {
        var capabilities = WslcCapabilityProbe.Parse(
            "wslc 3.0.5.0\nCopyright (c) Microsoft Corporation.",
            CurrentRunHelp,
            CurrentNetworkCreateHelp,
            CurrentVolumeCreateHelp,
            CurrentNetworkConnectHelp,
            CurrentStopHelp,
            CurrentImageBuildHelp,
            CurrentRestartHelp);

        capabilities.ProbeSucceeded.Should().BeTrue();
        capabilities.Version.Should().Be("3.0.5.0");
        capabilities.ParsedVersion.Should().Be(new Version(3, 0, 5, 0));
        capabilities.MeetsMinimumVersion.Should().BeTrue();
        WslVersionParser.MinimumVersion.Should().Be(new Version(2, 9, 3));

        capabilities.Supports(WslcCapabilityNames.ContainerRun).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Labels).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Ports).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Volumes).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Environment).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Network).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.ContainerName).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.RestartPolicy).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Healthcheck).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.StopSignal).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.StopTimeout).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Tmpfs).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Dns).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.ResourceLimits).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.NetworkAlias).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.NetworkCreate).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.NetworkLabels).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.NetworkConnect).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.VolumeCreate).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.VolumeLabels).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.ContainerRestart).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.ImageBuild).Should().BeTrue();

        // Current wslc has no --add-host flag; capability probing must report the gap honestly.
        capabilities.Supports(WslcCapabilityNames.ExtraHosts).Should().BeFalse();
        capabilities.MissingCapabilities.Should().Contain(WslcCapabilityNames.ExtraHosts);
    }

    [Fact]
    public void Parse_OlderEngineAtFloor_ReportsMissingFeaturesWithoutRaisingWslFloor()
    {
        var capabilities = WslcCapabilityProbe.Parse(
            "wslc 2.9.3.0",
            MinimalRunHelp,
            "wslc error (1): unknown command create",
            "wslc error (1): unknown command create",
            "wslc error (1): unknown command connect",
            "wslc error (1): unknown command stop",
            "wslc error (1): unknown command build",
            "wslc error (1): unknown command restart");

        capabilities.ProbeSucceeded.Should().BeTrue();
        capabilities.ParsedVersion.Should().Be(new Version(2, 9, 3, 0));
        capabilities.MeetsMinimumVersion.Should().BeTrue();
        WslVersionParser.MinimumVersion.Should().Be(new Version(2, 9, 3));

        capabilities.Supports(WslcCapabilityNames.Labels).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Ports).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Volumes).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Environment).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Network).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.ContainerName).Should().BeTrue();

        capabilities.Supports(WslcCapabilityNames.RestartPolicy).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.Healthcheck).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.StopSignal).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.Tmpfs).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.Dns).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.ResourceLimits).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.NetworkAlias).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.NetworkCreate).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.VolumeCreate).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.ContainerRestart).Should().BeFalse();
        capabilities.Supports(WslcCapabilityNames.ImageBuild).Should().BeFalse();

        capabilities.MissingCapabilities.Should().Contain(
            WslcCapabilityNames.RestartPolicy,
            WslcCapabilityNames.Healthcheck,
            WslcCapabilityNames.NetworkCreate,
            WslcCapabilityNames.ContainerRestart,
            WslcCapabilityNames.ImageBuild);
        capabilities.MissingCapabilities.Should().NotContain(WslcCapabilityNames.Labels);
    }

    [Fact]
    public void Parse_EngineBelowFloor_MarksFloorNotMet()
    {
        var capabilities = WslcCapabilityProbe.Parse(
            "wslc 2.1.5.0",
            CurrentRunHelp,
            CurrentNetworkCreateHelp,
            CurrentVolumeCreateHelp,
            CurrentNetworkConnectHelp,
            CurrentStopHelp,
            CurrentImageBuildHelp);

        capabilities.ProbeSucceeded.Should().BeTrue();
        capabilities.ParsedVersion.Should().Be(new Version(2, 1, 5, 0));
        capabilities.MeetsMinimumVersion.Should().BeFalse();
        WslVersionParser.MinimumVersion.Should().Be(new Version(2, 9, 3));
    }

    [Fact]
    public void Parse_UnavailableEngine_FailsClosedWithAllCapabilitiesMissing()
    {
        var capabilities = WslcCapabilityProbe.Parse(
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.",
            "wslc error (-1): wslc.exe could not be found.");

        capabilities.ProbeSucceeded.Should().BeFalse();
        capabilities.MeetsMinimumVersion.Should().BeFalse();
        capabilities.SupportedCapabilities.Should().BeEmpty();
        capabilities.MissingCapabilities.Should().BeEquivalentTo(WslcCapabilityNames.All);
    }

    [Fact]
    public void Parse_ProbesHealthDnsSubFlagsIndividually()
    {
        const string help = """
            Usage: wslc run [options] <image>
            Options:
              --health-cmd           Command to run to check health
              --health-interval      Time between running the check
              --health-timeout       Maximum time to allow one check to run
              --health-retries       Consecutive failures needed to report unhealthy
              --health-start-period  Start period for the container to initialize
              --no-healthcheck       Disable any container-specified HEALTHCHECK
              --dns                  Set custom DNS servers
              --dns-search           Set custom DNS search domains
              --dns-option           Set DNS options
            """;

        var capabilities = WslcCapabilityProbe.Parse(
            "wslc 3.0.5.0",
            help,
            null,
            null,
            null,
            null,
            null);

        capabilities.Supports(WslcCapabilityNames.Healthcheck).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.HealthcheckInterval).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.HealthcheckTimeout).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.HealthcheckRetries).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.HealthcheckStartPeriod).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.HealthcheckDisable).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.Dns).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.DnsSearch).Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.DnsOptions).Should().BeTrue();
    }

    [Theory]
    [InlineData("--file")]
    [InlineData("--tag")]
    [InlineData("--build-arg")]
    [InlineData("--target")]
    [InlineData("--label")]
    [InlineData("--no-cache")]
    [InlineData("--pull")]
    public void Parse_ImageBuildHelpMissingAnyEmittedFlag_DoesNotReportImageBuildCapability(string missingFlag)
    {
        var lines = new List<string>
        {
            "Builds an image from a Dockerfile.",
            "",
            "Usage:  wslc image build [options] <path>",
            "",
            "Options:"
        };
        foreach (var flag in new[] { "--file", "--tag", "--build-arg", "--target", "--label", "--no-cache", "--pull" })
        {
            if (flag == missingFlag)
                continue;
            lines.Add($"      {flag}   option");
        }

        var capabilities = WslcCapabilityProbe.Parse(
            "wslc 3.0.5.0",
            CurrentRunHelp,
            CurrentNetworkCreateHelp,
            CurrentVolumeCreateHelp,
            CurrentNetworkConnectHelp,
            CurrentStopHelp,
            string.Join('\n', lines));

        capabilities.ProbeSucceeded.Should().BeTrue();
        capabilities.Supports(WslcCapabilityNames.ImageBuild).Should().BeFalse();
        capabilities.MissingCapabilities.Should().Contain(WslcCapabilityNames.ImageBuild);
    }

    [Fact]
    public void ProbeCapabilitiesAsync_ShouldBeExposedOnDriverContract()
    {
        var method = typeof(IWslcDriver).GetMethod(
            nameof(IWslcDriver.ProbeCapabilitiesAsync),
            [typeof(CancellationToken)]);
        method.Should().NotBeNull();
        method!.ReturnType.Should().Be<Task<WslcCapabilities>>();

        typeof(WslcDriver).GetMethod(
                nameof(WslcDriver.ProbeCapabilitiesAsync),
                [typeof(CancellationToken)])
            .Should().NotBeNull();
    }
}
