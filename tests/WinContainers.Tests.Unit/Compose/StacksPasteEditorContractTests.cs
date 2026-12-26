using FluentAssertions;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Source-contract checks for the Stacks Compose YAML paste area and its large editor dialog.
/// </summary>
public sealed class StacksPasteEditorContractTests
{
    [Fact]
    public void StacksPasteArea_ShouldBeTallerAndOfferLargeEditor()
    {
        var stacksXaml = AppSource.Read("Pages/StacksControl.xaml");
        var stacksCode = AppSource.Read("Pages/StacksControl.xaml.cs");
        var dialogXaml = AppSource.Read("Pages/ComposeYamlEditorDialog.xaml");
        var dialogCode = AppSource.Read("Pages/ComposeYamlEditorDialog.xaml.cs");

        stacksXaml.Should().Contain("Header=\"Paste Compose YAML\"");
        stacksXaml.Should().NotContain("Height=\"150\"");
        stacksXaml.Should().Contain("Height=\"220\"");
        stacksXaml.Should().Contain("Click=\"ExpandYamlEditor_Click\"");
        stacksXaml.Should().Contain("AutomationProperties.Name=\"Open large Compose YAML editor\"");

        stacksCode.Should().Contain("new ComposeYamlEditorDialog(_viewModel.ImportYaml)");
        stacksCode.Should().Contain("_viewModel.ImportYaml = dialog.Yaml");

        dialogXaml.Should().Contain("x:Class=\"WinContainers_App.Pages.ComposeYamlEditorDialog\"");
        dialogXaml.Should().Contain("ContentDialogMaxWidth");
        dialogXaml.Should().Contain("ContentDialogMaxHeight");
        dialogXaml.Should().Contain("Height=\"520\"");
        dialogXaml.Should().Contain("AcceptsReturn=\"True\"");
        dialogXaml.Should().Contain("TextWrapping=\"NoWrap\"");
        dialogXaml.Should().NotContain("{Binding");

        dialogCode.Should().Contain("YamlBox.Text = yaml");
        dialogCode.Should().Contain("public string Yaml => YamlBox.Text");
    }
}
