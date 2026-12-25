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

    [Fact]
    public void MaskBuildArguments_ShouldMaskCharactersWhilePreservingLineBreaks()
    {
        const string text = "TOKEN=secret\r\nEMPTY=\nA=B";

        var masked = ImageBuildForm.MaskBuildArguments(text);

        masked.Should().HaveLength(text.Length);
        masked.Should().NotContain("TOKEN");
        masked.Should().NotContain("secret");
        masked.Should().Contain("\r\n");
        masked.Should().Contain("•");
        masked.Replace("•", string.Empty, StringComparison.Ordinal)
            .Should().Be("\r\n\n");
    }

    [Fact]
    public void MaskBuildArguments_ShouldReturnEmptyForNull()
    {
        ImageBuildForm.MaskBuildArguments(null).Should().BeEmpty();
        ImageBuildForm.MaskBuildArguments(string.Empty).Should().BeEmpty();
    }

    [Fact]
    public void ApplyMaskedSelectionEdit_ShouldReconstructActualTextAndCaretFromDisplayedEdits()
    {
        var actual = string.Empty;
        var oldDisplayed = ImageBuildForm.MaskBuildArguments(actual);
        var proposed = "TOKEN=secret";
        var edited = ImageBuildForm.ApplyMaskedSelectionEdit(actual, 0, 0, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("TOKEN=secret");
        edited.CaretIndex.Should().Be(actual.Length);

        oldDisplayed = ImageBuildForm.MaskBuildArguments(actual);
        proposed = oldDisplayed + "\r\nKEY=value";
        edited = ImageBuildForm.ApplyMaskedSelectionEdit(
            actual, oldDisplayed.Length, 0, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("TOKEN=secret\r\nKEY=value");
        edited.CaretIndex.Should().Be(actual.Length);

        oldDisplayed = ImageBuildForm.MaskBuildArguments(actual);
        proposed = oldDisplayed.Remove(2, 1);
        edited = ImageBuildForm.ApplyMaskedSelectionEdit(actual, 2, 1, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("TOEN=secret\r\nKEY=value");
        edited.CaretIndex.Should().Be(2);

        oldDisplayed = ImageBuildForm.MaskBuildArguments(actual);
        proposed = "NEW" + oldDisplayed[4..];
        edited = ImageBuildForm.ApplyMaskedSelectionEdit(actual, 0, 4, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("NEW=secret\r\nKEY=value");
        edited.CaretIndex.Should().Be(3);
    }

    [Fact]
    public void FormatOutputPaneSummary_ShouldBeValueFreeOnSuccess()
    {
        var result = new ImageBuildResult(
            Success: true,
            Tag: "myapp:latest",
            Output: "RUN echo super-secret-value",
            Truncated: false,
            ExitCode: 0);

        var summary = ImageBuildPresentation.FormatOutputPaneSummary(result);

        summary.Should().Be("Built image myapp:latest");
        summary.Should().NotContain("super-secret-value");
    }

    [Theory]
    [InlineData(ImageBuildFailureKinds.BuildFailed, 3, "Image build failed for myapp:latest (exit code 3)")]
    [InlineData(ImageBuildFailureKinds.Timeout, -1, "Image build timed out for myapp:latest")]
    [InlineData(ImageBuildFailureKinds.PolicyBlocked, 1, "Image build blocked by policy for myapp:latest")]
    public void FormatOutputPaneSummary_ShouldClassifyFailuresWithoutOutput(
        string failureKind,
        int exitCode,
        string expected)
    {
        var result = new ImageBuildResult(
            Success: false,
            Tag: "myapp:latest",
            Output: "RUN echo super-secret-value",
            Truncated: false,
            ExitCode: exitCode,
            FailureKind: failureKind);

        ImageBuildPresentation.FormatOutputPaneSummary(result).Should().Be(expected);
        ImageBuildPresentation.FormatOutputPaneSummary("myapp:latest", failureKind)
            .Should().NotContain("super-secret-value");
    }

    [Fact]
    public void FormatOutputPaneSummary_ShouldSummarizeClientFailureWithoutOutput()
    {
        const string secret = "super-secret-value";

        var summary = ImageBuildPresentation.FormatOutputPaneSummary("myapp:latest", failureKind: null);

        summary.Should().Be("Image build failed for myapp:latest");
        summary.Should().NotContain(secret);
        ImageBuildPresentation.FormatOutputPaneSummary("myapp:latest", ImageBuildFailureKinds.PolicyBlocked)
            .Should().Be("Image build blocked by policy for myapp:latest");
    }

    [Fact]
    public void FormatCancelledSummary_ShouldBeValueFree()
    {
        var summary = ImageBuildPresentation.FormatCancelledSummary("myapp:latest");

        summary.Should().Be("Image build cancelled for myapp:latest");
        summary.Should().NotContain("super-secret-value");
    }

    [Fact]
    public void FormatDialogError_ShouldProvideClearMessagesForFailureKinds()
    {
        var success = new ImageBuildResult(true, "app:latest", "output", false, 0);
        ImageBuildPresentation.FormatDialogError(success).Should().BeNull();
        ImageBuildPresentation.FormatDialogErrorTitle(null).Should().BeNull();

        var policy = new ImageBuildResult(
            false, "app:latest", "redacted output", false, 1, ImageBuildFailureKinds.PolicyBlocked);
        ImageBuildPresentation.FormatDialogError(policy)
            .Should().Contain("WSLContainerRegistryAllowlist")
            .And.Contain("allowlisted base image");
        ImageBuildPresentation.FormatDialogErrorTitle(policy.FailureKind).Should().Be("Blocked by policy");

        var timeout = new ImageBuildResult(
            false, "app:latest", "partial output", true, -1, ImageBuildFailureKinds.Timeout);
        ImageBuildPresentation.FormatDialogError(timeout)
            .Should().Contain("timed out");
        ImageBuildPresentation.FormatDialogErrorTitle(timeout.FailureKind).Should().Be("Build timed out");

        var failed = new ImageBuildResult(
            false, "app:latest", "error output", false, 9, ImageBuildFailureKinds.BuildFailed);
        ImageBuildPresentation.FormatDialogError(failed)
            .Should().Contain("failed")
            .And.Contain("9");
        ImageBuildPresentation.FormatDialogErrorTitle(failed.FailureKind).Should().Be("Build failed");
    }

    [Fact]
    public void FormatDialogOutput_ShouldIncludeTruncationNotice()
    {
        var result = new ImageBuildResult(
            Success: true,
            Tag: "app:latest",
            Output: "tail output",
            Truncated: true,
            ExitCode: 0);

        var output = ImageBuildPresentation.FormatDialogOutput(result);

        output.Should().Contain("truncated");
        output.Should().EndWith("tail output");
    }
}
