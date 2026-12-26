using System.Text.Json;
using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildOptionsTests
{
    [Fact]
    public void ToImageBuildRequest_ShouldCopyAllBuildOptionsAndNormalizeEmptyMaps()
    {
        var buildArgs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TOKEN"] = "build-secret",
            ["MODE"] = "release"
        };
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["org.example.version"] = "1"
        };
        var options = new ImageBuildOptions
        {
            ContextPath = @"C:\build\context",
            Dockerfile = @"C:\build\context\Dockerfile.dev",
            BuildArgs = buildArgs,
            Target = "runtime",
            Labels = labels,
            NoCache = true,
            Pull = true
        };

        var request = options.ToImageBuildRequest("app:latest");

        request.Tag.Should().Be("app:latest");
        request.ContextPath.Should().Be(options.ContextPath);
        request.Dockerfile.Should().Be(options.Dockerfile);
        request.BuildArgs.Should().BeEquivalentTo(buildArgs);
        request.Target.Should().Be(options.Target);
        request.Labels.Should().BeEquivalentTo(labels);
        request.NoCache.Should().BeTrue();
        request.Pull.Should().BeTrue();

        var empty = new ImageBuildOptions
        {
            ContextPath = @"C:\build\context",
            BuildArgs = new Dictionary<string, string>(StringComparer.Ordinal),
            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
        };
        var emptyRequest = empty.ToImageBuildRequest("empty:latest");
        emptyRequest.BuildArgs.Should().BeNull();
        emptyRequest.Labels.Should().BeNull();
    }

    [Fact]
    public void BuildArgumentNames_ShouldExposeSortedNamesOnly()
    {
        var options = new ImageBuildOptions
        {
            BuildArgs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Z_TOKEN"] = "z-secret-value",
                ["A_TOKEN"] = "a-secret-value"
            }
        };

        options.BuildArgumentNames.Should().Equal("A_TOKEN", "Z_TOKEN");
        options.BuildArgumentNames.Should().NotContain("secret-value");
        new ImageBuildOptions().BuildArgumentNames.Should().BeEmpty();
    }

    [Fact]
    public void ImageBuildRequest_ShouldKeepFlatPublicJsonContract()
    {
        var request = new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = @"C:\build\context",
            Dockerfile = "Dockerfile.dev",
            BuildArgs = new Dictionary<string, string>(StringComparer.Ordinal) { ["TOKEN"] = "json-secret" },
            Target = "runtime",
            Labels = new Dictionary<string, string>(StringComparer.Ordinal) { ["org.example"] = "yes" },
            NoCache = true,
            Pull = true
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var json = JsonSerializer.Serialize(request, options);
        using var document = JsonDocument.Parse(json);
        var propertyNames = document.RootElement.EnumerateObject().Select(property => property.Name).ToList();

        propertyNames.Should().BeEquivalentTo(
            "tag",
            "contextPath",
            "dockerfile",
            "buildArgs",
            "target",
            "labels",
            "noCache",
            "pull");
        document.RootElement.TryGetProperty("tag", out _).Should().BeTrue();

        var roundTrip = JsonSerializer.Deserialize<ImageBuildRequest>(json, options)!;
        roundTrip.Tag.Should().Be(request.Tag);
        roundTrip.ContextPath.Should().Be(request.ContextPath);
        roundTrip.Dockerfile.Should().Be(request.Dockerfile);
        roundTrip.BuildArgs.Should().BeEquivalentTo(request.BuildArgs);
        roundTrip.Target.Should().Be(request.Target);
        roundTrip.Labels.Should().BeEquivalentTo(request.Labels);
        roundTrip.NoCache.Should().BeTrue();
        roundTrip.Pull.Should().BeTrue();
    }
}
