using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinContainers_App.Pages;

public sealed partial class ComposeYamlEditorDialog : ContentDialog
{
    public ComposeYamlEditorDialog(string yaml)
    {
        InitializeComponent();
        YamlBox.Text = yaml ?? string.Empty;
        Opened += OnOpened;
    }

    public string Yaml => YamlBox.Text ?? string.Empty;

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        YamlBox.Focus(FocusState.Programmatic);
        YamlBox.Select(0, 0);
    }
}
