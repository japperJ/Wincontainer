using FluentAssertions;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class MaskedInputEditorTests
{
    [Fact]
    public void MaskBuildArguments_ShouldMaskCharactersWhilePreservingLineBreaks()
    {
        const string text = "TOKEN=secret\r\nEMPTY=\nA=B";

        var masked = MaskedInputEditor.MaskBuildArguments(text);

        masked.Should().HaveLength(text.Length);
        masked.Should().NotContain("TOKEN");
        masked.Should().NotContain("secret");
        masked.Should().Contain("\r\n");
        masked.Should().Contain("•");
        masked.Replace("•", string.Empty, StringComparison.Ordinal)
            .Should().Be("\r\n\n");
    }

    [Fact]
    public void MaskBuildArguments_ShouldReturnEmptyForNull()
    {
        MaskedInputEditor.MaskBuildArguments(null).Should().BeEmpty();
        MaskedInputEditor.MaskBuildArguments(string.Empty).Should().BeEmpty();
    }

    [Fact]
    public void ApplyMaskedSelectionEdit_ShouldReconstructActualTextAndCaretFromDisplayedEdits()
    {
        var actual = string.Empty;
        var oldDisplayed = MaskedInputEditor.MaskBuildArguments(actual);
        var proposed = "TOKEN=secret";
        var edited = MaskedInputEditor.ApplyMaskedSelectionEdit(actual, 0, 0, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("TOKEN=secret");
        edited.CaretIndex.Should().Be(actual.Length);

        oldDisplayed = MaskedInputEditor.MaskBuildArguments(actual);
        proposed = oldDisplayed + "\r\nKEY=value";
        edited = MaskedInputEditor.ApplyMaskedSelectionEdit(
            actual, oldDisplayed.Length, 0, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("TOKEN=secret\r\nKEY=value");
        edited.CaretIndex.Should().Be(actual.Length);

        oldDisplayed = MaskedInputEditor.MaskBuildArguments(actual);
        proposed = oldDisplayed.Remove(2, 1);
        edited = MaskedInputEditor.ApplyMaskedSelectionEdit(actual, 2, 1, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("TOEN=secret\r\nKEY=value");
        edited.CaretIndex.Should().Be(2);

        oldDisplayed = MaskedInputEditor.MaskBuildArguments(actual);
        proposed = "NEW" + oldDisplayed[4..];
        edited = MaskedInputEditor.ApplyMaskedSelectionEdit(actual, 0, 4, oldDisplayed, proposed);
        actual = edited.ActualText;
        actual.Should().Be("NEW=secret\r\nKEY=value");
        edited.CaretIndex.Should().Be(3);
    }
}
