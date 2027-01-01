using FluentAssertions;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Source-contract checks for the desktop Compatibility Review dialog. The row-selection rule
/// itself is covered by ComposeReviewContractTests through ComposeReview.GetDisplayRows.
/// </summary>
public sealed class ComposeStacksReviewContractTests
{
    [Fact]
    public void MultiServiceTemplate_ShouldStageTheOriginalYamlInStacksWithoutImportingOrApplying()
    {
        var catalog = AppSource.Read("Pages/TemplateCatalogControl.xaml.cs");
        var dashboard = AppSource.Read("Pages/DashboardPage.xaml.cs");
        var stacks = AppSource.Read("ViewModels/StacksViewModel.cs");

        catalog.Should().Contain("RequiresComposeProject(template.Compose)");
        catalog.Should().Contain("BeginImport(template.Compose, TemplateIds.FromName(template.Name))");
        catalog.Should().Contain("UseComposeTemplateRequested?.Invoke");
        catalog.Should().NotContain("ImportAsync()");
        catalog.Should().NotContain("ApplyReviewedAsync");
        dashboard.Should().Contain("UseComposeTemplateRequested += (_, _) => ShowSection(\"Stacks\")");

        var beginImport = stacks[stacks.IndexOf("public void BeginImport", StringComparison.Ordinal)..];
        beginImport = beginImport[..beginImport.IndexOf("public async Task", StringComparison.Ordinal)];
        beginImport.Should().Contain("_editingProjectName = null");
        beginImport.Should().Contain("ImportFilePath = string.Empty");
        beginImport.Should().Contain("ImportYaml = yaml");
        beginImport.Should().NotContain("_serviceClient");
        beginImport.Should().Contain("_editorGeneration++");
    }

    [Fact]
    public void ImportCompletion_ShouldOnlyClearItsOwnEditorGeneration()
    {
        var stacks = AppSource.Read("ViewModels/StacksViewModel.cs");
        var import = stacks[stacks.IndexOf("public async Task ImportAsync()", StringComparison.Ordinal)..];
        import.Split('\n', StringSplitOptions.TrimEntries).Should().ContainInOrder(
            "var generation = _editorGeneration;",
            "project.SetReview(result.Review);",
            "if (generation == _editorGeneration)",
            "{",
            "ImportYaml = string.Empty;",
            "ImportFilePath = string.Empty;",
            "ImportProjectName = string.Empty;",
            "_editingProjectName = null;",
            "Message = $\"Imported {result.Project.ProjectName}. Review the plan before applying it.\";",
            "}");
    }

    [Fact]
    public void StacksReview_ShouldShowSupportedBuildRowsUsingSharedDisplayRows()
    {
        var codeBehind = AppSource.Read("Pages/StacksControl.xaml.cs");

        codeBehind.Should().Contain("review.GetDisplayRows()");
        codeBehind.Should().NotContain("row.Outcome != ComposeReviewOutcome.Supported");
        codeBehind.Should().Contain("row.Message");
    }
}
