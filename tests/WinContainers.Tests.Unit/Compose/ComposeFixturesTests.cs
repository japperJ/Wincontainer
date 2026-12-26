using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeFixturesTests
{
    private const string MalformedSecret = "fixture-malformed-secret-do-not-leak";
    private const string RequiredSecret = "fixture-required-secret-do-not-leak";
    private const string IncludeSecret = "fixture-include-secret-do-not-leak";

    private static string FixturePath(string fileName)
        => Path.Combine(AppContext.BaseDirectory, "Compose", "Fixtures", fileName);

    [Fact]
    public void RealWorldFixture_ShouldParseDependsOnNetworksHealthchecksProfilesAndBuild()
    {
        var desired = ComposeFileParser.ParseFile(FixturePath("realworld-compose.yml"), new ComposeParseOptions
        {
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        });

        desired.ProjectName.Should().Be("realworld");
        desired.Services.Keys.Should().BeEquivalentTo("builder", "db", "web", "worker");

        var web = desired.Services["web"];
        web.Image.Should().Be("nginx:1.27");
        web.Environment["GREETING"].Should().Be("hello 1.27\n");
        web.Environment["HASH"].Should().Be("$not-interpolated");
        web.DependsOn["db"].Should().Be("service_healthy");
        web.Networks["frontend"].Aliases.Should().Equal("web", "app");
        web.Healthcheck!.Test.Should().Equal("CMD-SHELL", "curl -f http://localhost || exit 1");
        web.Healthcheck.Interval.Should().Be("10s");
        web.Healthcheck.Timeout.Should().Be("5s");
        web.Healthcheck.Retries.Should().Be(3);
        web.Healthcheck.StartPeriod.Should().Be("2s");

        var db = desired.Services["db"];
        db.Networks["backend"].Aliases.Should().BeEmpty();
        db.Healthcheck!.Test.Should().Equal("CMD", "pg_isready", "-U", "postgres");

        var worker = desired.Services["worker"];
        worker.Profiles.Should().Equal("jobs");
        worker.DependsOn["db"].Should().Be("service_started");

        var builder = desired.Services["builder"];
        builder.HasBuild.Should().BeTrue();
        builder.Profiles.Should().Equal("dev");
        builder.Image.Should().Be("realworld-builder:latest");
        builder.Build.Should().NotBeNull();
        builder.Build!.ContextPath.Should().Be(Path.GetFullPath(Path.GetDirectoryName(FixturePath("realworld-compose.yml"))!));
        builder.Build.Dockerfile.Should().Be(Path.GetFullPath(FixturePath("Dockerfile")));

        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "depends_on" && row.Outcome == ComposeReviewOutcome.Supported);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "networks" && row.Outcome == ComposeReviewOutcome.Supported);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "healthcheck" && row.Outcome == ComposeReviewOutcome.Supported);
        var builderReview = ComposeReviewPlanner.Build(
            desired,
            WslcCapabilities.AllSupported(),
            ComposeReviewPlanner.EmptySnapshot(),
            ["dev"]);
        builderReview.Rows.Should().Contain(row =>
            row.Service == "builder" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Supported);
        desired.ReviewRows.Should().NotContain(row =>
            row.Service == "builder" && row.Setting == "build");
        desired.ReviewRows.Should().NotContain(row =>
            row.Service == string.Empty && row.Setting == "networks" && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty && row.Setting == "x-common" && row.Outcome == ComposeReviewOutcome.Ignored);

        var json = System.Text.Json.JsonSerializer.Serialize(desired.ReviewRows);
        json.Should().NotContain("fixture-secret-do-not-leak");
        json.Should().NotContain("POSTGRES_PASSWORD");
        json.Should().NotContain("/usr/share/nginx/html");
    }

    [Fact]
    public void FailureFixture_WithMalformedYaml_ShouldFailClosedWithoutValueLeak()
    {
        Action act = () => ComposeFileParser.ParseFile(FixturePath("failure-malformed.yml"));

        var exception = act.Should().Throw<ComposeParseException>().Which;
        exception.Message.Should().Contain("Invalid Compose YAML");
        exception.Message.Should().NotContain(MalformedSecret);
    }

    [Fact]
    public void FailureFixture_WithUnresolvedRequiredVariable_ShouldFailClosedWithoutValueLeak()
    {
        Action act = () => ComposeFileParser.ParseFile(FixturePath("failure-required-var.yml"), new ComposeParseOptions
        {
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        });

        var exception = act.Should().Throw<ComposeParseException>().Which;
        exception.Message.Should().Contain("MISSING_TOKEN");
        exception.Message.Should().NotContain(RequiredSecret);
        exception.Message.Should().NotContain("set it before import");
    }

    [Fact]
    public void FailureFixture_WithInclude_ShouldRejectExplicitlyWithoutValueLeak()
    {
        Action act = () => ComposeFileParser.ParseFile(FixturePath("failure-include.yml"));

        var exception = act.Should().Throw<ComposeParseException>().Which;
        exception.Message.Should().Contain("include");
        exception.Message.Should().NotContain(IncludeSecret);
        exception.Message.Should().NotContain("other.yml");
    }
}
