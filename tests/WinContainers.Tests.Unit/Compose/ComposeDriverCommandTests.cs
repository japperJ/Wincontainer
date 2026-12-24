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

        command.Should().Be(
            "network create --label wincontainer.compose.managed=true --label wincontainer.compose.project=demo demo_default");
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

        command.Should().Be(
            "volume create --label wincontainer.compose.managed=true --label wincontainer.compose.project=demo demo_data");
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

        command.Should().Be(
            "run --detach --name demo-web --publish 8080:80 --volume demo_data:/usr/share/nginx/html " +
            "--env API_TOKEN=secret --network demo_default " +
            "--label wincontainer.compose.managed=true --label wincontainer.compose.project=demo --label wincontainer.compose.service=web " +
            "nginx:alpine");
    }

    [Fact]
    public void WslcCommands_Run_ContainerRunSpec_ShouldQuoteAwkwardLabelValues()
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

        command.Should().Be("run --detach --label \"wincontainer.compose.project=my project\" nginx:alpine");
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
