using FluentAssertions;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeDiagnosticsTests
{
    private const string SecretValue = "compose-diagnostics-secret-sentinel";

    [Theory]
    [InlineData("include:\n  - other.yml\nservices:\n  web:\n    image: nginx", "include")]
    [InlineData("extends:\n  file: base.yml\nservices:\n  web:\n    image: nginx", "extends")]
    [InlineData("services:\n  web:\n    image: nginx\n    extends:\n      file: base.yml\n      service: web", "extends")]
    public void Parse_WithIncludeOrExtends_ShouldRejectExplicitlyWithValueFreeMessage(
        string yaml,
        string key)
    {
        var document = yaml.Replace("nginx", $"nginx-{SecretValue}", StringComparison.Ordinal);

        Action act = () => ComposeFileParser.Parse(document, new ComposeParseOptions
        {
            DefaultProjectName = "unsupported"
        });
        var exception = act.Should().Throw<ComposeParseException>().Which;

        exception.Message.Should().Contain(key);
        exception.Message.Should().Contain("not supported");
        exception.Message.Should().NotContain(SecretValue);
        exception.Message.Should().NotContain("other.yml");
        exception.Message.Should().NotContain("base.yml");
        exception.Message.Should().NotContain("service: web");
    }

    [Fact]
    public void Parse_WithUnsupportedKeys_ShouldSurfaceIgnoredWarningAndBlockedRows()
    {
        const string yaml = """
            name: diagnostics
            version: "3.9"
            x-extension: &shared
              image: nginx
            license: MIT
            services:
              web:
                image: nginx
                logging:
                  driver: json-file
                restart: always
                deploy:
                  replicas: 2
                build: .
                depends_on:
                  db:
                    condition: service_healthy
                networks:
                  backend:
                    aliases: [web]
                healthcheck:
                  test: [CMD-SHELL, "exit 0"]
                  interval: 10s
              db:
                image: postgres:16
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "diagnostics" });

        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty && row.Setting == "x-extension"
            && row.Outcome == ComposeReviewOutcome.Ignored);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty && row.Setting == "license"
            && row.Outcome == ComposeReviewOutcome.Ignored);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "logging"
            && row.Outcome == ComposeReviewOutcome.Ignored);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "restart"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "deploy"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "depends_on"
            && row.Outcome == ComposeReviewOutcome.Supported);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "networks"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "healthcheck"
            && row.Outcome == ComposeReviewOutcome.Supported);

        var rowsJson = System.Text.Json.JsonSerializer.Serialize(desired.ReviewRows);
        rowsJson.Should().NotContain(SecretValue);
        desired.Services["web"].HasBuild.Should().BeTrue();
        desired.Services["web"].DependsOn["db"].Should().Be("service_healthy");
        desired.Services["web"].Networks["backend"].Aliases.Should().Equal("web");
        desired.Services["web"].Healthcheck!.Interval.Should().Be("10s");
    }

    [Theory]
    [InlineData("- just\n- a list\n")]
    [InlineData("services:\n  - web\n")]
    [InlineData("services:\n  web: nginx\n")]
    [InlineData("services:\n  web:\n    image: nginx\n    ports: 8080\n")]
    [InlineData("services:\n  web:\n    image: nginx\nvolumes:\n  - bad\n")]
    public void Parse_WithInvalidComposeStructure_ShouldFailClosed(string yaml)
    {
        var act = () => ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "invalid" });

        act.Should().Throw<ComposeParseException>();
    }
}
