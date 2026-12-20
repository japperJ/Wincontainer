using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSourceDisplayNamesTests
{
    [Fact]
    public void For_ReturnsTheRememberedContainerName()
    {
        var names = new LogSourceDisplayNames();
        var source = LogSource.Container("6da8bcc09fac");

        names.Remember(source.Id, "web-frontend");

        names.For(source).Should().Be("web-frontend");
    }

    [Fact]
    public void For_FallsBackToTheSourceDisplayNameWhenUnknown()
    {
        var names = new LogSourceDisplayNames();

        names.For(LogSource.Container("6da8bcc09fac")).Should().Be("6da8bcc09fac");
        names.For(LogSource.Output).Should().Be("Output");
    }

    [Fact]
    public void Remember_IgnoresOutputAndBlankValues()
    {
        var names = new LogSourceDisplayNames();

        names.Remember(LogSource.Output, "Ignored");
        names.Remember("6da8bcc09fac", "   ");
        names.Remember("", "web-frontend");

        names.For(LogSource.Output).Should().Be("Output");
        names.For(LogSource.Container("6da8bcc09fac")).Should().Be("6da8bcc09fac");
    }
}
