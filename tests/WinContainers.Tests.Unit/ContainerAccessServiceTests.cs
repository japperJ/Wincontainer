using FluentAssertions;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit;

public sealed class ContainerAccessServiceTests
{
    [Fact]
    public async Task SetAccessAsync_ShouldRecreateAndPersistConvertedConfiguration()
    {
        var calls = new List<string>();
        ContainerRunConfig? saved = null;
        var driver = new FakeDriver(calls);
        var service = new ContainerAccessService(
            driver,
            _ => new ContainerRunConfig
            {
                Image = "nginx",
                Ports = ["8080:80/tcp"],
                Volumes = ["data:/data"],
                Env = ["MODE=dev"],
                Network = "frontend"
            },
            (_, config) => saved = config);

        var result = await service.SetAccessAsync("container-id", true, "web");

        result.Success.Should().BeTrue();
        result.AllowLocalNetworkAccess.Should().BeTrue();
        result.Ports.Should().Equal("0.0.0.0:8080:80/tcp");
        calls.Should().Equal("stop:container-id", "remove:container-id", "run:web");
        driver.RunArguments.Should().Be(("nginx", "web", "0.0.0.0:8080:80/tcp", "data:/data", "MODE=dev", "frontend"));
        saved.Should().NotBeNull();
        saved!.AllowLocalNetworkAccess.Should().BeTrue();
        saved.Ports.Should().Equal("0.0.0.0:8080:80/tcp");
    }

    [Fact]
    public async Task SetAccessAsync_ShouldStopBeforeRemoveAndRun()
    {
        var calls = new List<string>();
        var service = new ContainerAccessService(
            new FakeDriver(calls),
            _ => new ContainerRunConfig { Image = "nginx", Ports = ["8080:80"] },
            (_, _) => { });

        await service.SetAccessAsync("id", false);

        calls.Should().Equal("stop:id", "remove:id", "run:id");
    }

    [Fact]
    public async Task SetAccessAsync_ShouldRejectMissingConfigWithoutDriverCalls()
    {
        var calls = new List<string>();
        var service = new ContainerAccessService(new FakeDriver(calls), _ => null, (_, _) => { });

        var result = await service.SetAccessAsync("missing", true);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("unavailable");
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task SetAccessAsync_ShouldRecreateFromProtectedConfigAndKeepEnvironmentProtected()
    {
        var directory = Path.Combine(
            AppContext.BaseDirectory,
            "container-config-tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            var store = new ContainerConfigFileStore(directory, new DpapiContainerConfigProtector());
            store.Save("web", new ContainerRunConfig
            {
                Image = "nginx",
                Ports = ["8080:80/tcp"],
                Volumes = ["data:/data"],
                Env = ["MODE=dev", "DB_PASSWORD=s3cret"],
                Network = "frontend"
            });

            var calls = new List<string>();
            var driver = new FakeDriver(calls);
            var service = new ContainerAccessService(driver, store.Load, store.Save);

            var enabled = await service.SetAccessAsync("container-id", true, "web");

            enabled.Success.Should().BeTrue();
            enabled.Ports.Should().Equal("0.0.0.0:8080:80/tcp");
            driver.RunEnv.Should().Equal("MODE=dev", "DB_PASSWORD=s3cret");

            var persisted = File.ReadAllText(store.GetFilePath("web"));
            persisted.Should().NotContain("s3cret");
            var saved = store.Load("web");
            saved.Should().NotBeNull();
            saved!.Env.Should().Equal("MODE=dev", "DB_PASSWORD=s3cret");
            saved.Ports.Should().Equal("0.0.0.0:8080:80/tcp");
            saved.AllowLocalNetworkAccess.Should().BeTrue();
            saved.Volumes.Should().Equal("data:/data");
            saved.Network.Should().Be("frontend");

            var disabled = await service.SetAccessAsync("container-id", false, "web");

            disabled.Success.Should().BeTrue();
            disabled.Ports.Should().Equal("127.0.0.1:8080:80/tcp");
            driver.RunEnv.Should().Equal("MODE=dev", "DB_PASSWORD=s3cret");
            store.Load("web")!.Ports.Should().Equal("127.0.0.1:8080:80/tcp");
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("remove")]
    [InlineData("run")]
    public async Task SetAccessAsync_ShouldPropagateDriverFailure(string failingOperation)
    {
        var calls = new List<string>();
        var service = new ContainerAccessService(
            new FakeDriver(calls) { FailingOperation = failingOperation },
            _ => new ContainerRunConfig { Image = "nginx", Ports = ["8080:80"] },
            (_, _) => { });

        var result = await service.SetAccessAsync("id", true);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("failed");
        if (failingOperation != "run")
            calls.Should().NotContain("run:id");
    }

    private sealed class FakeDriver(List<string> calls) : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        public string? FailingOperation { get; init; }
        public (string Image, string Name, string Port, string Volume, string Env, string Network)? RunArguments { get; private set; }
        public IReadOnlyList<string> RunEnv { get; private set; } = Array.Empty<string>();

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("ok");
        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());
        public Task<string> GetContainersAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> StopContainerAsync(string id, CancellationToken ct)
        {
            calls.Add($"stop:{id}");
            return Task.FromResult(FailingOperation == "stop" ? "wslc error (1): stop failed" : "ok");
        }
        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            calls.Add($"remove:{id}");
            return Task.FromResult(FailingOperation == "remove" ? "wslc error (1): remove failed" : "ok");
        }
        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult("");
        public Task<string> GetImagesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> PullImageAsync(string image, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<WinContainers.Core.ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageIdentityEvidence(image, ImageId: $"sha256:{image}"));
        public Task<string> GetVolumesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetNetworksAsync(CancellationToken ct) => Task.FromResult("[]");

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => Task.FromResult("ok");

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(
            string image,
            string? name = null,
            IEnumerable<string>? ports = null,
            IEnumerable<string>? volumes = null,
            IEnumerable<string>? env = null,
            CancellationToken ct = default,
            string? network = null,
            string? entrypoint = null,
            string? command = null)
        {
            calls.Add($"run:{name}");
            RunEnv = env?.ToList() ?? [];
            RunArguments = (
                image,
                name ?? "",
                ports?.Single() ?? "",
                volumes?.SingleOrDefault() ?? "",
                env?.FirstOrDefault() ?? "",
                network ?? "");
            return Task.FromResult(FailingOperation == "run" ? "wslc error (1): run failed" : "ok");
        }

        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) =>
            RunContainerAsync(spec.Image, spec.Name, spec.Ports, spec.Volumes, spec.Environment, ct, spec.Network, spec.Entrypoint, spec.Command);

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult("");
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult("");
    }
}

