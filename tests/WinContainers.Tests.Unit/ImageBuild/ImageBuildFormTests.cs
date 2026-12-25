using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildFormTests
{
    [Fact]
    public void Parse_ShouldBuildRequestFromAllFormFields()
    {
        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @" C:\src\app ",
            Dockerfile: " docker/Dockerfile.dev ",
            Tag: " myapp:latest ",
            BuildArguments: "TOKEN=secret-value\nEMPTY=",
            Target: " runtime ",
            Labels: "org.example.build=yes\norg.example.flags=a=b",
            NoCache: true,
            Pull: true));

        result.IsValid.Should().BeTrue();
        result.Error.Should().BeNull();
        result.Request.Should().NotBeNull();
        var request = result.Request!;
        request.ContextPath.Should().Be(@"C:\src\app");
        request.Dockerfile.Should().Be("docker/Dockerfile.dev");
        request.Tag.Should().Be("myapp:latest");
        request.BuildArgs.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["TOKEN"] = "secret-value",
            ["EMPTY"] = string.Empty
        });
        request.Target.Should().Be("runtime");
        request.Labels.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["org.example.build"] = "yes",
            ["org.example.flags"] = "a=b"
        });
        request.NoCache.Should().BeTrue();
        request.Pull.Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_ShouldRequireTag(string? tag)
    {
        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: null,
            Tag: tag ?? string.Empty,
            BuildArguments: null,
            Target: null,
            Labels: null,
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeFalse();
        result.Request.Should().BeNull();
        result.Error.Should().Contain("tag");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_ShouldRequireContext(string? context)
    {
        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: context ?? string.Empty,
            Dockerfile: null,
            Tag: "myapp:latest",
            BuildArguments: null,
            Target: null,
            Labels: null,
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeFalse();
        result.Request.Should().BeNull();
        result.Error.Should().Be("Choose a Build Context.");
    }

    [Fact]
    public void Parse_ShouldRejectMalformedBuildArgumentLineWithoutLeakingValue()
    {
        const string secret = "super-secret-value";

        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: null,
            Tag: "myapp:latest",
            BuildArguments: $"TOKEN=ok\nBROKEN {secret}",
            Target: null,
            Labels: null,
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeFalse();
        result.Request.Should().BeNull();
        result.Error.Should().Contain("Build Argument line 2");
        result.Error.Should().Contain("KEY=VALUE");
        result.Error.Should().NotContain(secret);
    }

    [Fact]
    public void Parse_ShouldRejectBlankBuildArgumentNameWithoutLeakingValue()
    {
        const string secret = "super-secret-value";

        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: null,
            Tag: "myapp:latest",
            BuildArguments: $"={secret}",
            Target: null,
            Labels: null,
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("line 1");
        result.Error.Should().Contain("name");
        result.Error.Should().NotContain(secret);
    }

    [Fact]
    public void Parse_ShouldRejectDuplicateBuildArgumentNameWithoutLeakingValues()
    {
        const string first = "first-secret";
        const string second = "second-secret";

        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: null,
            Tag: "myapp:latest",
            BuildArguments: $"TOKEN={first}\nTOKEN={second}",
            Target: null,
            Labels: null,
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("TOKEN");
        result.Error.Should().NotContain(first);
        result.Error.Should().NotContain(second);
    }

    [Fact]
    public void Parse_ShouldRejectMalformedLabelsWithoutLeakingValues()
    {
        const string value = "label-value";

        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: null,
            Tag: "myapp:latest",
            BuildArguments: null,
            Target: null,
            Labels: $"BROKEN {value}",
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("Label line 1");
        result.Error.Should().Contain("KEY=VALUE");
        result.Error.Should().NotContain(value);
    }

    [Fact]
    public void Parse_ShouldOmitBlankOptionalFieldsAndEmptyKeyValueMaps()
    {
        var result = ImageBuildForm.Parse(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: "   ",
            Tag: "myapp:latest",
            BuildArguments: "\n   \n",
            Target: " ",
            Labels: "",
            NoCache: false,
            Pull: false));

        result.IsValid.Should().BeTrue();
        var request = result.Request!;
        request.Dockerfile.Should().BeNull();
        request.BuildArgs.Should().BeNull();
        request.Target.Should().BeNull();
        request.Labels.Should().BeNull();
        request.NoCache.Should().BeFalse();
        request.Pull.Should().BeFalse();
    }
}
