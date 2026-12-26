using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpdateChannelContractTests
{
    [Fact]
    public void UpdateService_ShouldUseTheSelectedChannelExplicitlyForChecksAndDownloads()
    {
        var source = AppSource.Read("UpdateService.cs");

        source.Should().Contain("var updateManager = CreateUpdateManager(channel);");
        Regex.Matches(source, @"var updateManager = CreateUpdateManager\(channel\);").Count.Should().Be(2);
        source.Should().Contain("ExplicitChannel = normalizedChannel,");
        source.Should().Contain("AllowVersionDowngrade = true");
        source.Should().Contain("var isBeta = channel.Equals(BetaChannel, StringComparison.OrdinalIgnoreCase);");
        source.Should().Contain("var normalizedChannel = isBeta ? BetaChannel : StableChannel;");
        source.Should().NotContain("new GithubSource(GitHubRepoUrl, null, channel.Equals(BetaChannel, StringComparison.OrdinalIgnoreCase))");
    }
}
