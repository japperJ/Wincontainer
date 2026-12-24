using FluentAssertions;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit;

public class WslcResourceParserTests
{
    [Fact]
    public void ParseVolumes_ShouldHandleJsonArray_OnSingleLine()
    {
        var output = @"[{""Driver"":""guest"",""Name"":""stirling_data""},{""Driver"":""guest"",""Name"":""n8n_data""}]";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Should().HaveCount(2);
        volumes[0].Name.Should().Be("stirling_data");
        volumes[0].Details.Should().Contain("guest");
        volumes[1].Name.Should().Be("n8n_data");
    }

    [Fact]
    public void ParseVolumes_ShouldHandleJsonLines()
    {
        var output = @"{""Driver"":""guest"",""Name"":""stirling_data""}" + "\n" + @"{""Driver"":""guest"",""Name"":""n8n_data""}";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Should().HaveCount(2);
        volumes[0].Name.Should().Be("stirling_data");
        volumes[1].Name.Should().Be("n8n_data");
    }

    [Fact]
    public void ParseVolumes_ShouldNotShowBrackets_WhenArrayHasMultipleEntries()
    {
        var output = @"[{""Driver"":""guest"",""Name"":""webchat_html""}]";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Should().HaveCount(1);
        volumes[0].Name.Should().NotContain("[");
        volumes[0].Name.Should().NotContain("]");
        volumes[0].Details.Should().NotContain("[");
        volumes[0].Details.Should().NotContain("]");
    }

    [Fact]
    public void ParseNetworks_ShouldHandleJsonArray_OnSingleLine()
    {
        var output = @"[{""ID"":""abc"",""Name"":""bridge"",""Driver"":""bridge"",""Scope"":""local""},{""ID"":""def"",""Name"":""mynet"",""Driver"":""bridge"",""Scope"":""local""}]";

        var networks = WslcResourceParser.ParseNetworks(output);

        networks.Should().HaveCount(2);
        networks[0].Name.Should().Be("bridge");
        networks[0].CanDelete.Should().BeFalse();
        networks[1].Name.Should().Be("mynet");
        networks[1].CanDelete.Should().BeTrue();
    }

    [Fact]
    public void ParseVolumes_ShouldFallbackToTable_WhenOutputIsNotJson()
    {
        var output = "DRIVER  VOLUME NAME\nguest   my_data\nguest   other_data";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Should().HaveCount(2);
        volumes[0].Name.Should().Be("my_data");
        volumes[1].Name.Should().Be("other_data");
    }

    [Fact]
    public void ParseVolumes_ShouldReturnEmpty_WhenOutputIsEmpty()
    {
        WslcResourceParser.ParseVolumes("").Should().BeEmpty();
        WslcResourceParser.ParseVolumes(null).Should().BeEmpty();
    }

    [Fact]
    public void ParseVolumes_ShouldSkipEntriesWithoutName()
    {
        var output = @"[{""Driver"":""guest""},{""Driver"":""guest"",""Name"":""n8n_data""}]";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Should().HaveCount(1);
        volumes[0].Name.Should().Be("n8n_data");
    }

    [Fact]
    public void ParseVolumes_ShouldHandlePrettyPrintedJsonArray_AcrossMultipleLines()
    {
        var output = @"[
  {
    ""Driver"": ""guest"",
    ""Name"": ""297bbcf8cacaed278554e5ad7760f2f947274c8f2b450ba420cfd5ade9ccf12e""
  },
  {
    ""Driver"": ""guest"",
    ""Name"": ""heimdall_config""
  }
]";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Should().HaveCount(2);
        volumes[0].Name.Should().Be("297bbcf8cacaed278554e5ad7760f2f947274c8f2b450ba420cfd5ade9ccf12e");
        volumes[1].Name.Should().Be("heimdall_config");
    }

    [Fact]
    public void ParseNetworks_ShouldReturnEmpty_WhenJsonArrayIsEmpty()
    {
        var networks = WslcResourceParser.ParseNetworks("[]");

        networks.Should().BeEmpty();
    }

    [Fact]
    public void ParseVolumes_ShouldParseRealStringLabels()
    {
        var output = """
            [
              {
                "Driver": "guest",
                "Labels": "wincontainer.compose.managed=true,wincontainer.compose.project=demo,wincontainer.compose.resource=volume,note=key=with=equals",
                "Name": "demo_data",
                "Scope": "local"
              }
            ]
            """;

        var volumes = WslcResourceParser.ParseVolumes(output);

        var labels = volumes.Should().ContainSingle().Subject.Labels;
        labels["wincontainer.compose.project"].Should().Be("demo");
        labels["wincontainer.compose.managed"].Should().Be("true");
        labels["wincontainer.compose.resource"].Should().Be("volume");
        labels["note"].Should().Be("key=with=equals");
    }

    [Fact]
    public void ParseNetworks_ShouldParseStringAndObjectLabels()
    {
        var output = """
            [
              {
                "ID": "abc",
                "Labels": "wincontainer.compose.managed=true,wincontainer.compose.project=demo,wincontainer.compose.resource=network",
                "Name": "demo_default",
                "Driver": "bridge",
                "Scope": "local"
              },
              {
                "ID": "def",
                "Labels": { "wincontainer.compose.project": "other" },
                "Name": "other_default",
                "Driver": "bridge",
                "Scope": "local"
              }
            ]
            """;

        var networks = WslcResourceParser.ParseNetworks(output);

        networks.Should().HaveCount(2);
        networks[0].Labels["wincontainer.compose.project"].Should().Be("demo");
        networks[0].Labels["wincontainer.compose.resource"].Should().Be("network");
        networks[1].Labels["wincontainer.compose.project"].Should().Be("other");
    }
}
