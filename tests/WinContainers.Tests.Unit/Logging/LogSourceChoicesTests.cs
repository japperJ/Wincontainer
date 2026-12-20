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

    [Fact]
    public void BuildChoices_LabelsEachChoiceWithItsResolvedDisplayName()
    {
        var known = new[]
        {
            LogSource.Container("6da8bcc09fac"),
            LogSource.Output,
        };

        var choices = LogSourceChoices.BuildChoices(
            LogSource.Container("6da8bcc09fac"),
            known,
            source => source.Kind == LogSourceKind.Output ? "Output" : "web-frontend");

        choices.Select(choice => (choice.Source.Key, choice.DisplayName))
            .Should()
            .Equal(("output", "Output"), ("container:6da8bcc09fac", "web-frontend"));
    }
}
