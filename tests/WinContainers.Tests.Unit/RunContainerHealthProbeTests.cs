using System.Text.Json;
using FluentAssertions;
using WinContainers.Runtime;
using WinContainers.Service.Mcp;

namespace WinContainers.Tests.Unit;

public sealed class RunContainerHealthProbeTests
{
    private const string RunningInspectJson = "[{\"State\":{\"Running\":true,\"Status\":\"running\"}}]";

    private sealed class ProbeRecordingDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        public List<(string Id, string Command, string? Shell)> ExecShellCalls { get; } = [];
        public List<(string Id, string Command)> ExecCommandCalls { get; } = [];
        public string ShellResult { get; set; } = "ok";
        public string InspectResult { get; set; } = RunningInspectJson;

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("1.0.0");
        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());
        public Task<string> GetContainersAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult($"started {id}");
        public Task<string> StopContainerAsync(string id, CancellationToken ct) => Task.FromResult($"stopped {id}");
        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => Task.FromResult($"restarted {id}");
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult($"renamed {id}");
        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) => Task.FromResult($"removed {id}");
        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult(InspectResult);
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult("logs");
        public Task<string> GetImagesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> PullImageAsync(string image, CancellationToken ct) => Task.FromResult($"pulled {image}");
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult($"removed {id}");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<WinContainers.Core.ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageIdentityEvidence(image, ImageId: $"sha256:{image}"));
        public Task<string> GetVolumesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => Task.FromResult($"created {name}");
        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult($"created {name}");
        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => Task.FromResult($"removed {name}");
        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetNetworksAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => Task.FromResult($"created {name}");
        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult($"created {name}");
        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");
        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => Task.FromResult($"removed {name}");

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
            => Task.FromResult($"ran {image}");

        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct)
            => Task.FromResult($"ran {spec.Image}");

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default)
        {
            ExecCommandCalls.Add((id, command));
            return Task.FromResult("command output");
        }

        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default)
        {
            ExecShellCalls.Add((id, shellCommand, shell));
            return Task.FromResult(ShellResult);
        }
    }

    private static string ReadHttpHealth(string response)
    {
        using var doc = JsonDocument.Parse(response);
        return doc.RootElement.GetProperty("validation").GetProperty("httpHealth").GetString()!;
    }

    [Fact]
    public async Task RunContainer_HealthProbe_UsesShellWithContainerPortAndFallback()
    {
        var driver = new ProbeRecordingDriver();

        var response = await WincontainerTools.RunContainer(
            "nginx:latest",
            name: "probe-shell-test",
            ports: "8080:8081",
            driver: driver,
            ct: CancellationToken.None);

        driver.ExecCommandCalls.Should().BeEmpty();
        driver.ExecShellCalls.Should().ContainSingle();
        var call = driver.ExecShellCalls[0];
        call.Id.Should().Be("probe-shell-test");
        call.Command.Should().Contain("http://127.0.0.1:8081/");
        call.Command.Should().Contain("wget");
        call.Command.Should().Contain("curl");
        call.Command.Should().Contain("||");
        ReadHttpHealth(response).Should().Be("reachable");
    }

    [Fact]
    public async Task RunContainer_HealthProbe_SkipsUdpMappingsWhenSelectingHttpPort()
    {
        var driver = new ProbeRecordingDriver();

        var response = await WincontainerTools.RunContainer(
            "nginx:latest",
            name: "probe-udp-skip-test",
            ports: "5353:53/udp,8080:8080/tcp",
            driver: driver,
            ct: CancellationToken.None);

        driver.ExecShellCalls.Should().ContainSingle();
        driver.ExecShellCalls[0].Command.Should().Contain("http://127.0.0.1:8080/");
        driver.ExecShellCalls[0].Command.Should().NotContain(":53/");
        ReadHttpHealth(response).Should().Be("reachable");
    }

    [Fact]
    public async Task RunContainer_HealthProbe_DefaultsToPort80WhenNoPortsSupplied()
    {
        var driver = new ProbeRecordingDriver();

        await WincontainerTools.RunContainer(
            "nginx:latest",
            name: "probe-default-port-test",
            driver: driver,
            ct: CancellationToken.None);

        driver.ExecShellCalls.Should().ContainSingle();
        driver.ExecShellCalls[0].Command.Should().Contain("http://127.0.0.1:80/");
    }

    [Fact]
    public async Task RunContainer_HealthProbe_ShellErrorMapsToUnavailable()
    {
        var driver = new ProbeRecordingDriver
        {
            ShellResult = "wslc error (1): shell failed"
        };

        var response = await WincontainerTools.RunContainer(
            "nginx:latest",
            name: "probe-error-test",
            ports: "8080:8081",
            driver: driver,
            ct: CancellationToken.None);

        ReadHttpHealth(response).Should().Be("unavailable");
    }
}

