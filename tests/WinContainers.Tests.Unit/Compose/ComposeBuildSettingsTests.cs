using FluentAssertions;
using WinContainers.Core.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeBuildSettingsTests
{
    [Fact]
    public void BuildSettingKeys_ExposeStableComposeReviewKeys()
    {
        ComposeBuildSettings.Build.Should().Be("build");
        ComposeBuildSettings.Context.Should().Be("build.context");
        ComposeBuildSettings.Dockerfile.Should().Be("build.dockerfile");
        ComposeBuildSettings.Labels.Should().Be("build.labels");
        ComposeBuildSettings.ForKey("secrets").Should().Be("build.secrets");
    }

    [Theory]
    [InlineData("build", true)]
    [InlineData("build.context", true)]
    [InlineData("build.dockerfile", true)]
    [InlineData("build.secrets", true)]
    [InlineData("buildx", false)]
    [InlineData("image", false)]
    [InlineData("", false)]
    public void IsBuildSetting_RecognizesBuildAndBuildPrefixedKeys(string setting, bool expected)
    {
        ComposeBuildSettings.IsBuildSetting(setting).Should().Be(expected);
    }
}
