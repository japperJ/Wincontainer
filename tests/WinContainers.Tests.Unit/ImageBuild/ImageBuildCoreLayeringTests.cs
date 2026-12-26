using System.Reflection;
using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit.ImageBuild;

/// <summary>
/// Core is shared between Runtime, Service, AI, and App, so it must only keep the shared
/// Image Build contracts (models, failure kinds, runtime guidance, and pure form parsing).
/// UI-only wording and masked TextBox editor mechanics belong to the App layer.
/// </summary>
public sealed class ImageBuildCoreLayeringTests
{
    private static readonly Assembly CoreAssembly = typeof(ImageBuildRequest).Assembly;

    [Fact]
    public void Core_ShouldNotOwnUiPresentationOrDialogWording()
    {
        CoreAssembly.GetType("WinContainers.Core.ImageBuildPresentation").Should().BeNull();
        CoreAssembly.GetType("WinContainers.Core.ImageBuildFailureDescriptor").Should().BeNull();
        typeof(ImageBuildFailureKinds)
            .GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)
            .Should().BeNull();
        typeof(ImageBuildFailureGuidance)
            .GetField("TimeoutDialog", BindingFlags.Public | BindingFlags.Static)
            .Should().BeNull();
        typeof(ImageBuildFailureGuidance)
            .GetField("OutputTruncatedNotice", BindingFlags.Public | BindingFlags.Static)
            .Should().BeNull();
    }

    [Fact]
    public void Core_ShouldNotOwnMaskedTextEditorMechanics()
    {
        typeof(ImageBuildForm)
            .GetMethod("MaskBuildArguments", BindingFlags.Public | BindingFlags.Static)
            .Should().BeNull();
        typeof(ImageBuildForm)
            .GetMethod("ApplyMaskedSelectionEdit", BindingFlags.Public | BindingFlags.Static)
            .Should().BeNull();
        typeof(ImageBuildForm)
            .GetField("MaskCharacter", BindingFlags.Public | BindingFlags.Static)
            .Should().BeNull();
        CoreAssembly.GetType("WinContainers.Core.MaskedSelectionEditResult").Should().BeNull();
    }

    [Fact]
    public void Core_ShouldKeepSharedFailureKindsAndRuntimeGuidance()
    {
        ImageBuildFailureKinds.PolicyBlocked.Should().Be("policy_blocked");
        ImageBuildFailureKinds.BuildFailed.Should().Be("build_failed");
        ImageBuildFailureKinds.Timeout.Should().Be("timeout");
        ImageBuildFailureKinds.All.Should().BeEquivalentTo(
            ImageBuildFailureKinds.PolicyBlocked,
            ImageBuildFailureKinds.BuildFailed,
            ImageBuildFailureKinds.Timeout);
        ImageBuildFailureKinds.TryParse(ImageBuildFailureKinds.PolicyBlocked, out var parsed).Should().BeTrue();
        parsed.Should().Be(ImageBuildFailureKinds.PolicyBlocked);

        ImageBuildFailureGuidance.TimeoutMinutes.Should().Be(30);
        ImageBuildFailureGuidance.PolicyBlocked.Should().Contain("WSLContainerRegistryAllowlist");
        ImageBuildFailureGuidance.PolicyBlocked.Should().Contain("allowlisted base image");
        ImageBuildFailureGuidance.Timeout.Should().Contain(
            $"after {ImageBuildFailureGuidance.TimeoutMinutes} minutes");
    }
}
