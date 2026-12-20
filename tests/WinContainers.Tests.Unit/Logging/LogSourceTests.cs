using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSourceTests
{
    [Fact]
    public void Container_WithTheSameId_ProducesEqualKeys()
    {
        var first = LogSource.Container("abc123");
        var second = LogSource.Container("abc123");

        first.Should().Be(second);
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Container_WithDifferentIds_IsNotEqual()
    {
        LogSource.Container("abc123").Should().NotBe(LogSource.Container("def456"));
    }

    [Fact]
    public void Output_IsDistinctFromEveryContainer()
    {
        LogSource.Output.Should().Be(LogSource.Output);
        LogSource.Output.Should().NotBe(LogSource.Container("output"));
        LogSource.Output.Kind.Should().Be(LogSourceKind.Output);
    }

    [Fact]
    public void Key_IsStableForTheRegistryAndSettings()
    {
        LogSource.Container("abc123").Key.Should().Be("container:abc123");
        LogSource.Output.Key.Should().Be("output");
    }

    [Fact]
    public void DisplayName_IsReadableInThePickerAndTitle()
    {
        LogSource.Output.DisplayName.Should().Be("Output");
        LogSource.Container("abc123").DisplayName.Should().Be("abc123");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Container_RejectsAMissingId(string id)
    {
        var act = () => LogSource.Container(id);

        act.Should().Throw<ArgumentException>();
    }
}
