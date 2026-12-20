using FluentAssertions;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Guards the ticket boundary: the Log Session core lives in WinContainers.Core and must not
/// reach for UI types or for the runtime that talks to WSLC.
/// </summary>
public sealed class CoreLoggingBoundaryTests
{
    [Fact]
    public void LoggingSources_DoNotReferenceUiOrRuntimeTypes()
    {
        var directory = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../src/WinContainers.Core/Logging"));
        Directory.Exists(directory).Should().BeTrue();

        var files = Directory.GetFiles(directory, "*.cs");
        files.Should().NotBeEmpty();

        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            source.Should().NotContain("Microsoft.UI", $"UI types belong in the App ({Path.GetFileName(file)})");
            source.Should().NotContain("DispatcherQueue", $"UI types belong in the App ({Path.GetFileName(file)})");
            source.Should().NotContain("ObservableCollection", $"UI collections belong in the App ({Path.GetFileName(file)})");
            source.Should().NotContain("CommunityToolkit", $"UI helpers belong in the App ({Path.GetFileName(file)})");
            source.Should().NotContain("WinContainers.Runtime", $"runtime execution belongs behind WslcDriver ({Path.GetFileName(file)})");
        }
    }
}
