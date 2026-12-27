using FluentAssertions;
using WinContainers.AI;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.Ai;

public sealed class RunContainerValidationTests
{
    [Fact]
    public async Task RunContainer_ShouldNotPersistConfigWhenDriverReturnsValidationError()
    {
        var name = "wc-validation-" + Guid.NewGuid().ToString("N");
        var driver = new ValidationErrorRunDriver();
        var compose = new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose" + Guid.NewGuid().ToString("N")));
        var tools = new ToolImplementations(driver, compose, null, new ImageBuildService(driver));

        try
        {
            var result = await tools.run_container("bad image", name);

            result.Should().StartWith("Validation error:");
            ContainerConfigStore.LoadConfig(name).Should().BeNull();
        }
        finally
        {
            ContainerConfigStore.DeleteConfig(name);
        }
    }

    private sealed class ValidationErrorRunDriver : FakeDriver
    {
        public override Task<string> RunContainerAsync(
            string image,
            string? name = null,
            IEnumerable<string>? ports = null,
            IEnumerable<string>? volumes = null,
            IEnumerable<string>? env = null,
            CancellationToken ct = default,
            string? network = null,
            string? entrypoint = null,
            string? command = null) =>
            Task.FromResult("Validation error: Image name or id must start with a letter or digit.");
    }
}
