using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Guards the entries offered by the Log Window source picker: the always-available
/// Output feed, the current source, and every source already known to the registry.
/// </summary>
public sealed class LogSourceChoicesTests
{
    [Fact]
    public void Build_ListsOutputFirstThenContainersSortedAndDistinct()
    {
        var known = new[]
        {
            LogSource.Container("b"),
            LogSource.Container("a"),
            LogSource.Output,
            LogSource.Container("a"),
        };

        var choices = LogSourceChoices.Build(LogSource.Container("b"), known);

        choices.Select(choice => choice.Key).Should().Equal("output", "container:a", "container:b");
    }

    [Fact]
    public void Build_AlwaysOffersOutputAndTheCurrentSource()
    {
        LogSourceChoices.Build(LogSource.Container("z"), [])
            .Select(choice => choice.Key)
            .Should()
            .Equal("output", "container:z");
    }
}
