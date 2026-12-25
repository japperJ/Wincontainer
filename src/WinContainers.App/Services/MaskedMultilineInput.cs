using Microsoft.UI.Xaml.Controls;
using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// Adapts a multiline <see cref="TextBox"/> into a masked KEY=VALUE input for Build Arguments.
/// The real text lives only in this dialog-scoped adapter; the TextBox displays masked characters
/// and keeps line breaks so selection and caret positions stay 1:1 with the real text.
/// </summary>
public sealed class MaskedMultilineInput
{
    private readonly TextBox _textBox;
    private string _actualText = string.Empty;
    private bool _updating;

    public MaskedMultilineInput(TextBox textBox)
    {
        _textBox = textBox ?? throw new ArgumentNullException(nameof(textBox));
        _textBox.BeforeTextChanging += OnBeforeTextChanging;
    }

    public string ActualText => _actualText;

    public void Clear()
    {
        _updating = true;
        try
        {
            _actualText = string.Empty;
            _textBox.Text = string.Empty;
        }
        finally
        {
            _updating = false;
        }
    }

    private void OnBeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        if (_updating)
            return;

        args.Cancel = true;

        var oldDisplayed = sender.Text ?? string.Empty;
        var proposed = args.NewText ?? string.Empty;
        _actualText = ImageBuildForm.ApplyMaskedSelectionEdit(
            _actualText,
            sender.SelectionStart,
            sender.SelectionLength,
            oldDisplayed,
            proposed);

        var masked = ImageBuildForm.MaskBuildArguments(_actualText);
        var insertedLength = Math.Max(0, proposed.Length - Math.Max(0, oldDisplayed.Length - sender.SelectionLength));
        var caret = Math.Clamp(sender.SelectionStart + insertedLength, 0, masked.Length);

        _updating = true;
        try
        {
            _textBox.Text = masked;
            _textBox.SelectionStart = caret;
            _textBox.SelectionLength = 0;
        }
        finally
        {
            _updating = false;
        }
    }
}
