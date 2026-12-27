using FluentAssertions;
using WinContainers.Core;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit;

public sealed class TerminalCommandPreviewTests
{
    [Fact]
    public void BuildWslc_ShouldReturnNullInsteadOfThrowingForUnsetPlaceholder()
    {
        var preview = TerminalCommandPreview.BuildWslc(
            parameters => WslcCommands.ContainerStart(
                parameters.TryGetValue("Id", out var id) ? id : "<id>"),
            new Dictionary<string, string>());

        preview.Should().BeNull();
    }

    [Fact]
    public void BuildWslc_ShouldFormatStructuredArgumentsForValidParameters()
    {
        var preview = TerminalCommandPreview.BuildWslc(
            parameters => WslcCommands.ContainerStart(parameters["Id"]),
            new Dictionary<string, string> { ["Id"] = "web-1" });

        preview.Should().Be("wslc container start web-1");
    }

    [Fact]
    public void BuildWslc_ShouldReturnNullWhenCommandHasNoWslcPreview()
    {
        var preview = TerminalCommandPreview.BuildWslc(
            _ => null,
            new Dictionary<string, string>());

        preview.Should().BeNull();
    }

    [Fact]
    public void TerminalViewModel_ShouldUseSafePreviewHelper()
    {
        var source = AppSource.Read("ViewModels/TerminalViewModel.cs");

        source.Should().Contain("TerminalCommandPreview.BuildWslc(commandDef.BuildWslcArgs, parameters)");
        source.Should().NotContain("WslcCommands.FormatCommandLine(args)");
    }
}
