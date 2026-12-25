using FluentAssertions;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Source-contract checks for the desktop Compatibility Review dialog. The row-selection rule
/// itself is covered by ComposeReviewContractTests through ComposeReview.GetDisplayRows.
/// </summary>
public sealed class ComposeStacksReviewContractTests
{
    [Fact]
    public void StacksReview_ShouldShowSupportedBuildRowsUsingSharedDisplayRows()
    {
        var codeBehind = AppSource.Read("Pages/StacksControl.xaml.cs");

        codeBehind.Should().Contain("review.GetDisplayRows()");
        codeBehind.Should().NotContain("row.Outcome != ComposeReviewOutcome.Supported");
        codeBehind.Should().Contain("row.Message");
    }
}
