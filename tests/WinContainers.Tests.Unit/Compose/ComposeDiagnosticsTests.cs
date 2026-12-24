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
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "deploy.replicas"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "depends_on"
            && row.Outcome == ComposeReviewOutcome.Supported);
         desired.ReviewRows.Should().Contain(row =>
             row.Service == "web" && row.Setting == "networks"
             && row.Outcome == ComposeReviewOutcome.Supported);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "healthcheck"
            && row.Outcome == ComposeReviewOutcome.Supported);

        var rowsJson = System.Text.Json.JsonSerializer.Serialize(desired.ReviewRows);
        rowsJson.Should().NotContain(SecretValue);
         desired.Services["web"].HasBuild.Should().BeTrue();
         desired.Services["web"].Restart.Should().Be("always");
        desired.Services["web"].DependsOn["db"].Should().Be("service_healthy");
        desired.Services["web"].Networks["backend"].Aliases.Should().Equal("web");
        desired.Services["web"].Healthcheck!.Interval.Should().Be("10s");
    }

    [Fact]
    public void Parse_UnsupportedLongFormSubkeysAndBehaviorKeys_AreBlockedOrIgnoredWithWarning()
    {
        const string yaml = """
            name: subkeys
            services:
              web:
                image: nginx
                privileged: true
                ports:
                  - target: 80
                    published: 8080
                    mode: host
                    name: web-http
                volumes:
                  - type: volume
                    source: data
                    target: /data
                    consistency: cached
                deploy:
                  resources:
                    limits:
                      cpus: "0.5"
                      memory: 128M
                      devices: []
                depends_on:
                  db:
                    condition: service_started
                    restart: true
                networks:
                  backend:
                    aliases: [web]
                    ipv4_address: 172.20.0.5
              db:
                image: postgres:16
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "subkeys" });

        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "privileged" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "ports.mode" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "ports.name" && row.Outcome == ComposeReviewOutcome.Ignored);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "volumes.consistency" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "deploy.resources.limits.devices" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "depends_on.restart" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "networks.ipv4_address" && row.Outcome == ComposeReviewOutcome.Blocked);
    }

    [Fact]
    public void Parse_UnsupportedVolumeType_IsBlockedInsteadOfTreatedAsBind()
    {
        const string yaml = """
            name: volumetype
            services:
              web:
                image: nginx
                volumes:
                  - type: npipe
                    source: ignored
                    target: /data
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "volumetype" });

        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "volumes.type" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.Services["web"].Volumes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("70000:80")]
    [InlineData("8080:70000")]
    [InlineData("abc:80")]
    [InlineData("9000-9001:80")]
    [InlineData("80/icmp")]
    [InlineData("1:2:3:4")]
    public void Parse_InvalidPortEntries_FailClosed(string port)
    {
        var yaml = $"services:\n  web:\n    image: nginx\n    ports:\n      - \"{port}\"\n";
        var act = () => ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "badport" });

        act.Should().Throw<ComposeParseException>().WithMessage("*port*");
    }

    [Theory]
    [InlineData("abc", "256M")]
    [InlineData("0", "256M")]
    [InlineData("-1", "256M")]
    [InlineData("0.5", "not-a-size")]
    [InlineData("0.5", "0")]
    public void Parse_InvalidDeployResourceValues_FailClosed(string cpus, string memory)
    {
        var yaml = $"""
            services:
              web:
                image: nginx
                deploy:
                  resources:
                    limits:
                      cpus: "{cpus}"
                      memory: "{memory}"
            """;
        var act = () => ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "badresources" });

        act.Should().Throw<ComposeParseException>();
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
