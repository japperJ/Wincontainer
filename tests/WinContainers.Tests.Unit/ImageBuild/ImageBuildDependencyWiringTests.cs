using FluentAssertions;
using WinContainers.AI;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildDependencyWiringTests
{
    [Fact]
    public void ComposeProjectService_ShouldRequireImageBuildService()
    {
        var constructor = typeof(ComposeProjectService).GetConstructors().Should().ContainSingle().Subject;
        var parameter = constructor.GetParameters().Single(p => p.ParameterType == typeof(ImageBuildService));

        parameter.IsOptional.Should().BeFalse();
        parameter.HasDefaultValue.Should().BeFalse();
    }

    [Fact]
    public void AgentToolRegistry_ShouldRequireImageBuildService()
    {
        var constructor = typeof(AgentToolRegistry).GetConstructors().Should().ContainSingle().Subject;
        var parameter = constructor.GetParameters().Single(p => p.ParameterType == typeof(ImageBuildService));

        parameter.IsOptional.Should().BeFalse();
        parameter.HasDefaultValue.Should().BeFalse();
    }

    [Fact]
    public void ToolImplementations_ShouldRequireImageBuildService()
    {
        var constructor = typeof(ToolImplementations).GetConstructors().Should().ContainSingle().Subject;
        var parameter = constructor.GetParameters().Single(p => p.ParameterType == typeof(ImageBuildService));

        parameter.IsOptional.Should().BeFalse();
        parameter.HasDefaultValue.Should().BeFalse();
    }

    [Fact]
    public void Services_ShouldNotConstructFallbackImageBuildService()
    {
        foreach (var path in new[]
        {
            "../../../../../src/WinContainers.App/Services/AiChatService.cs",
            "../../../../../src/WinContainers.AI/AgentToolRegistry.cs",
            "../../../../../src/WinContainers.Runtime/Compose/ComposeProjectService.cs"
        })
        {
            var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path)));
            source.Should().NotContain("new ImageBuildService");
        }
    }
}
