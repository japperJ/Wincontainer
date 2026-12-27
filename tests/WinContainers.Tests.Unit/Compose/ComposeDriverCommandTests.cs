using System.Reflection;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeDriverCommandTests
{
    [Fact]
    public void WslcCommands_NetworkCreate_ShouldEmitTypedLabels()
    {
        var labels = new Dictionary<string, string>
        {
            [ComposeLabels.Project] = "demo",
            [ComposeLabels.Managed] = "true"
        };

        var command = WslcCommands.NetworkCreate("demo_default", labels);

        command.Should().Equal(
            "network", "create",
            "--label", "wincontainer.compose.managed=true",
            "--label", "wincontainer.compose.project=demo",
            "demo_default");
    }

    [Fact]
    public void WslcCommands_VolumeCreate_ShouldEmitTypedLabels()
    {
        var labels = new Dictionary<string, string>
        {
            [ComposeLabels.Project] = "demo",
            [ComposeLabels.Managed] = "true"
        };

        var command = WslcCommands.VolumeCreate("demo_data", labels);

        command.Should().Equal(
            "volume", "create",
            "--label", "wincontainer.compose.managed=true",
            "--label", "wincontainer.compose.project=demo",
            "demo_data");
    }

    [Fact]
    public void WslcCommands_Run_ContainerRunSpec_ShouldEmitTypedOptionsAndLabels()
    {
        var spec = new ContainerRunSpec
        {
            Image = "nginx:alpine",
            Name = "demo-web",
            Ports = ["8080:80"],
            Volumes = ["demo_data:/usr/share/nginx/html"],
            Environment = ["API_TOKEN=secret"],
            Network = "demo_default",
            Labels = new Dictionary<string, string>
            {
                [ComposeLabels.Project] = "demo",
                [ComposeLabels.Service] = "web",
                [ComposeLabels.Managed] = "true"
            }
        };

        var command = WslcCommands.Run(spec);

        command.Should().Equal(
            "run", "--detach",
            "--name", "demo-web",
            "--publish", "8080:80",
            "--volume", "demo_data:/usr/share/nginx/html",
            "--env", "API_TOKEN=secret",
            "--network", "demo_default",
            "--label", "wincontainer.compose.managed=true",
            "--label", "wincontainer.compose.project=demo",
            "--label", "wincontainer.compose.service=web",
            "nginx:alpine");
    }

    [Fact]
    public void WslcCommands_Run_ContainerRunSpec_ShouldKeepAwkwardLabelValuesAsSingleTokens()
    {
        var spec = new ContainerRunSpec
        {
            Image = "nginx:alpine",
            Labels = new Dictionary<string, string>
            {
                [ComposeLabels.Project] = "my project"
            }
        };

        var command = WslcCommands.Run(spec);

        command.Should().Equal(
            "run", "--detach", "--label", "wincontainer.compose.project=my project", "nginx:alpine");
    }

    [Fact]
    public void WslcCommands_Run_ContainerRunSpec_ShouldEmitComposeProjectionOptions()
    {
        var spec = new ContainerRunSpec
        {
            Image = "api:latest",
            Network = "demo_default",
            NetworkAliases = ["api", "backend"],
            Tmpfs = ["/run:size=64m"],
            Dns = ["1.1.1.1"],
            DnsSearch = ["example.test"],
            DnsOptions = ["ndots:1"],
            RestartPolicy = "unless-stopped",
            StopSignal = "SIGTERM",
            StopTimeoutSeconds = 12,
            CpuLimit = "0.5",
            MemoryLimit = "256m",
            PidsLimit = 64,
            Healthcheck = new ContainerHealthcheckSpec
            {
                Test = ["CMD-SHELL", "curl -f http://localhost/health"],
                Interval = "10s",
                Timeout = "3s",
                Retries = 3,
                StartPeriod = "5s"
            }
        };

        WslcCommands.Run(spec).Should().Equal(
            "run", "--detach",
            "--tmpfs", "/run:size=64m",
            "--dns", "1.1.1.1",
            "--dns-search", "example.test",
            "--dns-option", "ndots:1",
            "--network", "demo_default",
            "--network-alias", "api",
            "--network-alias", "backend",
            "--restart", "unless-stopped",
            "--stop-signal", "SIGTERM",
            "--stop-timeout", "12",
            "--cpus", "0.5",
            "--memory", "256m",
            "--pids-limit", "64",
            "--health-cmd", "curl -f http://localhost/health",
            "--health-interval", "10s",
            "--health-timeout", "3s",
            "--health-retries", "3",
            "--health-start-period", "5s",
            "api:latest");
    }

    [Fact]
    public void WslcCommands_ShouldBuildTypedNetworkConnectAndStopCommands()
    {
        WslcCommands.NetworkConnect("demo_backend", "api-1", ["api", "backend"])
            .Should().Equal(
                "network", "connect",
                "--network-alias", "api",
                "--network-alias", "backend",
                "demo_backend", "api-1");
        WslcCommands.ContainerStop("api-1", "SIGINT", 7)
            .Should().Equal("container", "stop", "--signal", "SIGINT", "--time", "7", "api-1");
    }

    [Fact]
    public void WslcCommands_ShouldBuildTypedPostStartHostEntryCommand()
    {
        var command = WslcCommands.ContainerAddHostEntry("api-1", "gateway.local", "172.18.0.1");

        command.Take(5).Should().Equal("container", "exec", "api-1", "sh", "-c");
        command.Should().HaveCount(6);
        command[5].Should().Contain("/etc/hosts");
        command[5].Should().Contain("gateway.local");
        command[5].Should().Contain("172.18.0.1");
    }

    [Fact]
    public void WslcCommands_ContainerRestart_ShouldEmitStructuredTokensAndValidateId()
    {
        WslcCommands.ContainerRestart("abc123").Should().Equal("container", "restart", "abc123");

        var act = () => WslcCommands.ContainerRestart("id with space");
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void WslcImageIdentityParser_ShouldParseImageIdAndDigest()
    {
        var fromDigest = WslcImageIdentityParser.Parse(
            "nginx:alpine",
            """[{"Id":"sha256:image-id","RepoDigests":["nginx@sha256:content-digest"]}]""");
        fromDigest.ImageId.Should().Be("sha256:image-id");
        fromDigest.Digest.Should().Be("sha256:content-digest");
        fromDigest.StableIdentity.Should().Be("sha256:content-digest");
        fromDigest.HasError.Should().BeFalse();

        var fromIdOnly = WslcImageIdentityParser.Parse(
            "nginx:alpine",
            """{"ID":"img-1"}""");
        fromIdOnly.ImageId.Should().Be("img-1");
        fromIdOnly.StableIdentity.Should().Be("img-1");
        fromIdOnly.HasError.Should().BeFalse();
    }

    [Fact]
    public void WslcImageIdentityParser_ShouldReportRuntimeErrorWithoutThrowing()
    {
        var evidence = WslcImageIdentityParser.Parse("nginx:alpine", "wslc error (1): image not found");

        evidence.HasError.Should().BeTrue();
        evidence.StableIdentity.Should().BeNull();
    }

    [Fact]
    public void ComposeDriverSurface_ShouldNotExposeRawArgumentPassThrough()
    {
        var rawParameterNames = new HashSet<string>(StringComparer.Ordinal) { "args", "arguments", "extraArgs", "rawArgs" };

        typeof(IWslcDriver).GetMethods()
            .Should().NotContain(method =>
                method.Name.Contains("Raw", StringComparison.OrdinalIgnoreCase)
                || method.GetParameters().Any(parameter => rawParameterNames.Contains(parameter.Name ?? string.Empty)));

        typeof(WslcCommands).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Should().NotContain(method =>
                method.Name.Contains("Raw", StringComparison.OrdinalIgnoreCase)
                || method.GetParameters().Any(parameter => rawParameterNames.Contains(parameter.Name ?? string.Empty)));
    }

    [Fact]
    public void WslcContainerParser_ShouldParseCommaSeparatedStringLabels()
    {
        const string json = """
            [
              {
                "ID": "c1",
                "Names": "demo-web",
                "Status": "Up 2 minutes",
                "Labels": "wincontainer.compose.project=demo,wincontainer.compose.service=web,wincontainer.compose.managed=true,wincontainer.compose.config-hash=abc=123"
              }
            ]
            """;

        var containers = WslcContainerParser.ParseContainers(json);

        var labels = containers.Single().Labels;
        labels.Should().NotBeNull();
        labels![ComposeLabels.Project].Should().Be("demo");
        labels[ComposeLabels.Service].Should().Be("web");
        labels[ComposeLabels.Managed].Should().Be("true");
        labels[ComposeLabels.ConfigHash].Should().Be("abc=123");
    }
}
