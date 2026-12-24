using FluentAssertions;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeYamlSafetyTests
{
    [Fact]
    public void Parse_ShouldSupportAnchorsMergeKeysAndExplicitKeyPrecedence()
    {
        // A plain anchor merge at service level.
        const string validYaml = """
            x-common: &common
              image: nginx:alpine
              environment:
                BASE: from-anchor
                OVERRIDDEN: from-anchor
            services:
              web:
                <<: *common
                image: nginx:explicit
                container_name: anchor-web
            """;

        var desired = ComposeFileParser.Parse(validYaml, new ComposeParseOptions { DefaultProjectName = "anchors" });
        var web = desired.Services["web"];
        web.Image.Should().Be("nginx:explicit");
        web.ContainerName.Should().Be("anchor-web");
        web.Environment["BASE"].Should().Be("from-anchor");
        web.Environment["OVERRIDDEN"].Should().Be("from-anchor");

        // Top-level extension fields are surfaced as ignored-warning rows, not silently dropped.
        desired.ReviewRows.Should().Contain(row => row.Setting == "x-common" && row.Message.Contains("warning"));
    }

    [Fact]
    public void Parse_ShouldPreferExplicitKeysAndEarlierEntriesInMergeSequence()
    {
        const string yaml = """
            x-env-first: &first
              SHARED: first
              FIRST: yes
            x-env-second: &second
              SHARED: second
              SECOND: yes
            services:
              web:
                image: nginx
                environment:
                  <<: [*first, *second]
                  EXPLICIT: yes
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "merge" });

        var env = desired.Services["web"].Environment;
        env["SHARED"].Should().Be("first");
        env["FIRST"].Should().Be("yes");
        env["SECOND"].Should().Be("yes");
        env["EXPLICIT"].Should().Be("yes");
    }

    [Fact]
    public void Parse_ShouldPreserveLiteralAndFoldedBlockScalars()
    {
        const string yaml = """
            services:
              web:
                image: nginx
                environment:
                  LITERAL: |
                    line1
                    line2
                  FOLDED: >
                    folded one
                    folded two
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "blocks" });

        var env = desired.Services["web"].Environment;
        env["LITERAL"].Should().Be("line1\nline2\n");
        env["FOLDED"].Should().Be("folded one folded two");
    }

    [Fact]
    public void Parse_WithCustomLocalTag_ShouldRejectWithoutTypeActivation()
    {
        const string yaml = """
            services:
              web:
                image: !custom nginx
            """;

        var act = () => ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "tags" });

        act.Should().Throw<ComposeParseException>().WithMessage("*tag*");
    }

    [Fact]
    public void Parse_WithDangerousGlobalTag_ShouldRejectWithoutValueLeak()
    {
        const string yaml = """
            services:
              web:
                image: !!System.Diagnostics.Process secret-tag-value
            """;

        var act = () => ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "tags" });

        var exception = act.Should().Throw<ComposeParseException>().Which;
        exception.Message.Should().NotContain("secret-tag-value");
        exception.Message.Should().NotContain("Process");
    }

    [Fact]
    public void Parse_WithCyclicAnchor_ShouldFailClosed()
    {
        const string yaml = """
            services:
              web:
                image: nginx
                environment: &loop
                  SELF: *loop
            """;

        var act = () => ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "cycle" });

        act.Should().Throw<ComposeParseException>();
    }
}
