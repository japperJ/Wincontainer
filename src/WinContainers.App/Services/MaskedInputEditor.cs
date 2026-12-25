namespace WinContainers_App.Services;

/// <summary>Result of applying an edit to masked display text, including the new caret position.</summary>
public sealed record MaskedSelectionEditResult(string ActualText, int CaretIndex);

/// <summary>
/// Pure editor mechanics for the masked multiline Build Arguments TextBox: masking display
/// text and reconstructing the real text and caret position after edits. UI-only; Core keeps
/// only the shared form parsing and validation.
/// </summary>
public static class MaskedInputEditor
{
    public const char MaskCharacter = '\u2022';

    public static string MaskBuildArguments(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] != '\r' && chars[i] != '\n')
                chars[i] = MaskCharacter;
        }

        return new string(chars);
    }

    /// <summary>
    /// Reconstructs the real masked input text after the user edited the masked display text.
    /// The edit replaces the current selection at <paramref name="selectionStart"/> with the
    /// newly inserted characters from the proposed display text. Each displayed character other
    /// than line breaks maps 1:1 to one real character.
    /// </summary>
    public static MaskedSelectionEditResult ApplyMaskedSelectionEdit(
        string? actualText,
        int selectionStart,
        int selectionLength,
        string? oldDisplayedText,
        string? proposedDisplayedText)
    {
        var actual = actualText ?? string.Empty;
        var oldDisplayed = oldDisplayedText ?? string.Empty;
        var proposed = proposedDisplayedText ?? string.Empty;

        var safeStart = Math.Clamp(selectionStart, 0, actual.Length);
        var safeRemoved = Math.Clamp(selectionLength, 0, actual.Length - safeStart);
        var displayedRemaining = Math.Max(0, oldDisplayed.Length - selectionLength);
        var insertedLength = Math.Max(0, proposed.Length - displayedRemaining);
        var insertedStart = Math.Min(safeStart, proposed.Length);
        insertedLength = Math.Min(insertedLength, proposed.Length - insertedStart);
        var inserted = proposed.Substring(insertedStart, insertedLength);

        var updated = string.Concat(
            actual.AsSpan(0, safeStart),
            inserted,
            actual.AsSpan(safeStart + safeRemoved));
        var caret = Math.Clamp(safeStart + inserted.Length, 0, updated.Length);
        return new MaskedSelectionEditResult(updated, caret);
    }
}
