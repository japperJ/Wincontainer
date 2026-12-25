using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.AI;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.AI;

/// <summary>
/// Metadata for one agent tool, including its safety classification.
/// </summary>
public sealed record AgentTool(AIFunction Function, bool Destructive);

/// <summary>
/// Builds the agent tool set over <see cref="IWslcDriver"/> and provides
/// preview text and safety classification for each tool.
/// </summary>
public sealed class AgentToolRegistry
{
    /// <summary>Tools whose effects cannot be easily undone. They require user confirmation.</summary>
    public static readonly IReadOnlySet<string> DestructiveToolNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "remove_container",
        "remove_image",
        "remove_volume",
        "remove_network",
    };

    private readonly List<AgentTool> _tools;
    private readonly ToolImplementations _implementations;

    public AgentToolRegistry(IWslcDriver driver, ComposeFileSaver compose)
        : this(driver, compose, null)
    {
    }

    public AgentToolRegistry(
        IWslcDriver driver,
        ComposeFileSaver compose,
        IComposeProjectService? composeProjectService,
        ImageBuildService? imageBuildService = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(compose);

        _implementations = new ToolImplementations(driver, compose, composeProjectService, imageBuildService);
        var methods = typeof(ToolImplementations)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        _tools = [];
        foreach (var method in methods)
        {
            if (string.Equals(method.Name, "deploy_compose_stack", StringComparison.Ordinal)
                && composeProjectService is null)
            {
                continue;
            }

            var function = AIFunctionFactory.Create(method, _implementations, new AIFunctionFactoryOptions
            {
                Name = method.Name,
            });
            _tools.Add(new AgentTool(
                function,
                DestructiveToolNames.Contains(method.Name)
                || string.Equals(method.Name, "deploy_compose_stack", StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Supplies the app's human approval boundary for the reviewed Compose tool. This is
    /// deliberately separate from the normal destructive-action switch: Compose approval is
    /// required even when that switch (the assistant's auto-approve setting) is disabled.
    /// </summary>
    public void SetComposeApprovalHandler(
        Func<ComposeReview, AgentStep, CancellationToken, Task<bool>>? approvalHandler)
        => _implementations.SetComposeApprovalHandler(approvalHandler);

    /// <summary>All tools, as required by <see cref="ChatOptions.Tools"/>.</summary>
    public IReadOnlyList<AITool> Tools => _tools.Select(t => t.Function).ToList();

    public AgentTool? Find(string name) => _tools.FirstOrDefault(t => t.Function.Name == name);

    /// <summary>Returns whether a tool call can materially affect the host or container state.</summary>
    public static bool RequiresConfirmation(string name, IReadOnlyDictionary<string, object?>? arguments)
    {
        if (DestructiveToolNames.Contains(name) || name is "exec_command" or "deploy_compose_stack" or "build_image")
            return true;

        return name == "run_container"
            && arguments is not null
            && arguments.TryGetValue("volumes", out var volumes)
            && HasNonEmptyValue(volumes);
    }

    private static bool HasNonEmptyValue(object? value)
    {
        if (value is null)
            return false;
        if (value is string text)
            return !string.IsNullOrWhiteSpace(text);
        if (value is IEnumerable values)
            return values.Cast<object?>().Any(HasNonEmptyValue);

        return !string.IsNullOrWhiteSpace(value.ToString());
    }

    /// <summary>Builds a short human-readable description of an action.</summary>
    public static string BuildPreview(string name, IReadOnlyDictionary<string, object?> args)
    {
        object? GetValue(string key) => args.TryGetValue(key, out var value) ? value : null;
        string? Get(string key) => GetValue(key)?.ToString();
        string? GetNonEmpty(string key)
        {
            var value = GetValue(key);
            return HasNonEmptyValue(value) ? FormatValue(value) : null;
        }

        var preview = name switch
        {
            "list_containers" => "List all containers",
            "list_images" => "List all images",
            "list_volumes" => "List all volumes",
            "list_networks" => "List all networks",
            "inspect_container" => $"Inspect container '{Get("id")}'",
            "inspect_image" => $"Inspect image '{Get("id")}'",
            "inspect_volume" => $"Inspect volume '{Get("name")}'",
            "get_container_logs" => $"Get logs for container '{Get("id")}'",
            "start_container" => $"Start container '{Get("id")}'",
            "stop_container" => $"Stop container '{Get("id")}'",
            "rename_container" => $"Rename container '{Get("id")}' to '{Get("name")}'",
            "run_container" => $"Run container from image '{Get("image")}'",
            "exec_command" => $"Run command in container '{Get("id")}': {Get("command")}",
            "pull_image" => $"Pull image '{Get("image")}'",
            "build_image" => BuildImagePreview(args),
            "remove_image" => $"Remove image '{Get("id")}'",
            "create_volume" => $"Create volume '{Get("name")}'",
            "remove_volume" => $"Remove volume '{Get("name")}'",
            "create_network" => $"Create network '{Get("name")}'",
            "remove_network" => $"Remove network '{Get("name")}'",
            "remove_container" => $"Remove container '{Get("id")}'",
            "save_compose_file" => $"Save compose file '{Get("filename")}'",
            "deploy_compose_stack" => "Review and deploy a Compose Project",
            _ => name,
        };

        if (name == "run_container")
        {
            if (GetNonEmpty("volumes") is { } volumes)
                preview += $" with mounts: {volumes}";
            if (GetNonEmpty("command") is { } command)
                preview += $" with command: {command}";
        }

        return preview;
    }

    private static string FormatValue(object? value) => value is string text
        ? text
        : value is IEnumerable values
            ? string.Join(",", values.Cast<object?>().Select(item => item?.ToString()))
            : value?.ToString() ?? string.Empty;

    private static string BuildImagePreview(IReadOnlyDictionary<string, object?> args)
    {
        var tag = args.TryGetValue("tag", out var tagValue) ? tagValue?.ToString() : null;
        var contextPath = args.TryGetValue("contextPath", out var contextValue) ? contextValue?.ToString() : null;
        var preview = $"Build image '{tag}' from Build Context '{contextPath}'";

        if (args.TryGetValue("target", out var targetValue) && HasNonEmptyValue(targetValue))
            preview += $" with target: {FormatPreviewScalar(targetValue)}";

        if (args.TryGetValue("buildArgs", out var buildArgsValue))
        {
            var names = GetMapKeys(buildArgsValue);
            if (names.Count > 0)
                preview += $" with Build Arguments: {string.Join(", ", names)}";
        }

        return preview;
    }

    private static string FormatPreviewScalar(object? value) => value is string text
        ? text
        : value is null or IEnumerable
            ? string.Empty
            : value.ToString() ?? string.Empty;

    private static IReadOnlyList<string> GetMapKeys(object? value)
    {
        if (value is null)
            return [];

        if (value is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return [];
            return NormalizeKeys(element.EnumerateObject().Select(property => property.Name));
        }

        if (value is IDictionary dictionary)
        {
            return NormalizeKeys(dictionary.Keys.Cast<object?>().Select(key => key?.ToString()));
        }

        if (value is IEnumerable<KeyValuePair<string, object?>> objectPairs)
            return NormalizeKeys(objectPairs.Select(pair => pair.Key));

        if (value is IEnumerable<KeyValuePair<string, string>> stringPairs)
            return NormalizeKeys(stringPairs.Select(pair => pair.Key));

        return [];
    }

    private static IReadOnlyList<string> NormalizeKeys(IEnumerable<string?> keys) => keys
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .Select(name => name!)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToList();
}

/// <summary>
/// The concrete tool implementations. Each public method becomes an agent tool;
/// descriptions come from <see cref="DescriptionAttribute"/> on the method and
/// its parameters. The method name is the tool name.
/// </summary>
public sealed class ToolImplementations
{
    private readonly IWslcDriver _driver;
    private readonly ComposeFileSaver _compose;
    private readonly IComposeProjectService? _composeProjectService;
    private readonly ImageBuildService _imageBuildService;
    private Func<ComposeReview, AgentStep, CancellationToken, Task<bool>>? _composeApprovalHandler;

    private static readonly JsonSerializerOptions ImageBuildJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public ToolImplementations(
        IWslcDriver driver,
        ComposeFileSaver compose,
        IComposeProjectService? composeProjectService = null,
        ImageBuildService? imageBuildService = null)
    {
        _driver = driver;
        _compose = compose;
        _composeProjectService = composeProjectService;
        _imageBuildService = imageBuildService ?? new ImageBuildService(driver);
    }

    internal void SetComposeApprovalHandler(
        Func<ComposeReview, AgentStep, CancellationToken, Task<bool>>? approvalHandler)
        => _composeApprovalHandler = approvalHandler;

    [Description("List all containers managed by the runtime. Returns JSON output from wslc.")]
    public async Task<string> list_containers(CancellationToken ct) => await _driver.GetContainersAsync(ct);

    [Description("Inspect a container and return detailed configuration and status information.")]
    public async Task<string> inspect_container([Description("Container ID or name")] string id, CancellationToken ct)
        => await _driver.InspectContainerAsync(id, ct);

    [Description("Get the recent logs of a container.")]
    public async Task<string> get_container_logs(
        [Description("Container ID or name")] string id,
        [Description("Number of log lines to return")] int tail = 200,
        CancellationToken ct = default)
        => await _driver.GetContainerLogsAsync(id, tail, ct);

    [Description("Start a stopped container by ID or name.")]
    public async Task<string> start_container([Description("Container ID or name")] string id, CancellationToken ct)
        => await _driver.StartContainerAsync(id, ct);

    [Description("Stop a running container by ID or name.")]
    public async Task<string> stop_container([Description("Container ID or name")] string id, CancellationToken ct)
        => await _driver.StopContainerAsync(id, ct);

    [Description("Run (create and start) a new container from an image, optionally attached to a named network.")]
    public async Task<string> run_container(
        [Description("Image name, e.g. 'nginx:latest' or 'myapp:1.0'")] string image,
        [Description("Optional container name")] string? name = null,
        [Description("Comma-separated port mappings, e.g. '80:80,8080:80'")] string? ports = null,
        [Description("Comma-separated volume mounts, e.g. '/host:/container,/data:/data'")] string? volumes = null,
        [Description("Comma-separated environment variables, e.g. 'KEY1=value1,KEY2=value2'")] string? env = null,
        [Description("Optional network name to attach the container to, e.g. 'famnet'")] string? network = null,
        [Description("Optional command to run inside the container, e.g. 'sleep 30'")] string? command = null,
        CancellationToken ct = default)
    {
        var portList = ports?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];
        var portConversion = PortBindingConverter.ConvertLocalOnly(portList);
        if (!portConversion.Success)
            return $"Validation error: {portConversion.Error}";

        var convertedPorts = portConversion.Bindings.ToList();
        var volumeList = volumes?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];
        var envList = env?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];
        var result = await _driver.RunContainerAsync(image, name, convertedPorts, volumeList, envList, ct, network, entrypoint: null, command: command);
        if (!string.IsNullOrWhiteSpace(name)
            && !result.TrimStart().StartsWith("wslc error (", StringComparison.OrdinalIgnoreCase)
            && !result.TrimStart().StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
        {
            ContainerConfigStore.SaveConfig(name!, new ContainerRunConfig
            {
                Image = image,
                Ports = convertedPorts,
                Volumes = volumeList,
                Env = envList,
                Network = network,
                Command = command,
                AllowLocalNetworkAccess = false
            });
        }

        return result;
    }

    [Description("Execute a command inside a running container and return its output.")]
    public async Task<string> exec_command(
        [Description("Container ID or name")] string id,
        [Description("Command to run, e.g. 'ls -la'")] string command,
        CancellationToken ct)
        => await _driver.ExecCommandAsync(id, command, ct);

    [Description("Pull an image from a registry.")]
    public async Task<string> pull_image([Description("Image name, e.g. 'nginx:latest'")] string image, CancellationToken ct)
        => await _driver.PullImageAsync(image, ct);

    [Description("Build an image from a Dockerfile and local Build Context. Build Arguments values are protected and never returned; only argument names appear in confirmation previews. Returns a redacted structured result with success, tag, output, truncated, exitCode, and optional failureKind.")]
    public async Task<string> build_image(
        [Description("Tag for the built image, e.g. 'myapp:latest'")] string tag,
        [Description("Existing fully qualified local directory path used as the Build Context")] string contextPath,
        [Description("Optional Dockerfile path, relative to the Build Context")] string? dockerfile = null,
        [Description("Optional Build Arguments map from argument name to value")] Dictionary<string, string>? buildArgs = null,
        [Description("Optional multi-stage build target")] string? target = null,
        [Description("Optional image labels map")] Dictionary<string, string>? labels = null,
        [Description("Do not use the build cache")] bool noCache = false,
        [Description("Always attempt to pull newer base images")] bool pull = false,
        CancellationToken ct = default)
    {
        var request = new ImageBuildRequest
        {
            Tag = tag,
            ContextPath = contextPath,
            Dockerfile = dockerfile,
            BuildArgs = buildArgs is null ? null : new Dictionary<string, string>(buildArgs, StringComparer.Ordinal),
            Target = target,
            Labels = labels is null ? null : new Dictionary<string, string>(labels, StringComparer.Ordinal),
            NoCache = noCache,
            Pull = pull
        };
        var result = await _imageBuildService.BuildAsync(request, ct);
        return JsonSerializer.Serialize(result, ImageBuildJsonOptions);
    }

    [Description("List all downloaded images.")]
    public async Task<string> list_images(CancellationToken ct) => await _driver.GetImagesAsync(ct);

    [Description("Inspect an image and return detailed metadata.")]
    public async Task<string> inspect_image([Description("Image ID or name")] string id, CancellationToken ct)
        => await _driver.InspectImageAsync(id, ct);

    [Description("Delete an image by ID or name. This is destructive and cannot be undone.")]
    public async Task<string> remove_image([Description("Image ID or name")] string id, CancellationToken ct)
        => await _driver.RemoveImageAsync(id, ct);

    [Description("List all storage volumes.")]
    public async Task<string> list_volumes(CancellationToken ct) => await _driver.GetVolumesAsync(ct);

    [Description("Create a new named volume.")]
    public async Task<string> create_volume([Description("Volume name")] string name, CancellationToken ct)
        => await _driver.CreateVolumeAsync(name, ct);

    [Description("Delete a volume by name. This is destructive and cannot be undone.")]
    public async Task<string> remove_volume([Description("Volume name")] string name, CancellationToken ct)
        => await _driver.RemoveVolumeAsync(name, ct);

    [Description("Inspect a volume and return detailed information.")]
    public async Task<string> inspect_volume([Description("Volume name")] string name, CancellationToken ct)
        => await _driver.InspectVolumeAsync(name, ct);

    [Description("List all container networks.")]
    public async Task<string> list_networks(CancellationToken ct) => await _driver.GetNetworksAsync(ct);

    [Description("Create a new container network.")]
    public async Task<string> create_network([Description("Network name")] string name, CancellationToken ct)
        => await _driver.CreateNetworkAsync(name, ct);

    [Description("Delete a network by name. This is destructive and cannot be undone.")]
    public async Task<string> remove_network([Description("Network name")] string name, CancellationToken ct)
        => await _driver.RemoveNetworkAsync(name, ct);

    [Description("Delete a container by ID or name. This is destructive and cannot be undone. Pass force=true to remove a running container.")]
    public async Task<string> remove_container([Description("Container ID or name")] string id, [Description("Force removal of a running container")] bool force = false, CancellationToken ct = default)
        => await _driver.RemoveContainerAsync(id, force, ct);

    [Description("Save a docker-compose YAML file to disk and return the file path. Use this when the user asks for a multi-service setup or wants to keep a compose file.")]
    public async Task<string> save_compose_file(
        [Description("File name without extension, e.g. 'my-stack'")] string filename,
        [Description("The full docker-compose YAML content")] string yaml,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await Task.Yield();
        return _compose.Save(filename, yaml);
    }

    [Description("Import a Compose YAML project, show its redacted compatibility review, and deploy it only after explicit human approval. The review and result never include secret values.")]
    public async Task<string> deploy_compose_stack(
        [Description("The full Compose YAML content to import")] string yaml,
        [Description("Optional Compose project name")] string? name = null,
        [Description("Optional comma-separated Compose profiles to activate")] string? profiles = null,
        CancellationToken ct = default)
    {
        if (_composeProjectService is null)
            return ComposeAgentResult.Failure("compose_unavailable", "Compose deployment is unavailable.");

        if (string.IsNullOrWhiteSpace(yaml))
            return ComposeAgentResult.Failure("invalid_request", "Compose YAML is required.");

        if (_composeApprovalHandler is null)
            return ComposeAgentResult.Failure("approval_required", "Deployment requires explicit approval on the redacted Compatibility Review.");

        try
        {
            var request = new ComposeImportRequest(yaml, name);
            var selectedProfiles = ParseProfiles(profiles);
            var imported = await _composeProjectService.ReviewImportAsync(request, selectedProfiles, ct);
            var review = imported.Review;
            if (review is null)
                return ComposeAgentResult.Failure("review_unavailable", "The Compose compatibility review could not be created.");

            var approvalStep = new AgentStep
            {
                Name = "deploy_compose_stack",
                Preview = ComposeAgentResult.ReviewPreview(review)
            };
            var approved = await _composeApprovalHandler(review, approvalStep, ct);
            if (!approved)
            {
                _composeProjectService.DiscardReview(review.ReviewToken);
                return ComposeAgentResult.Failure("approval_required", "Deployment was not approved after the redacted Compatibility Review.");
            }

            var outcome = await _composeProjectService.ApplyImportAsync(
                request,
                review.ReviewToken,
                selectedProfiles,
                ct);
            return ComposeAgentResult.Outcome(outcome);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Parser/runtime exceptions can contain interpolated or echoed Compose values. Do
            // not pass exception text across the AI boundary.
            return ComposeAgentResult.Failure("compose_deployment_failed", "Compose deployment could not be completed.");
        }
    }

    private static IReadOnlyList<string> ParseProfiles(string? profiles) =>
        string.IsNullOrWhiteSpace(profiles)
            ? []
            : profiles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(profile => profile, StringComparer.Ordinal)
                .ToList();
}

/// <summary>Value-free projection used at the AI boundary for Compose review and outcomes.</summary>
internal static class ComposeAgentResult
{
    private static readonly IReadOnlySet<string> FailureReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "runtime_error", "blocked_configuration", "preflight_failed", "project_not_found",
        "invalid_token", "token_expired", "config_drift", "inventory_drift", "image_drift",
        "compose_unavailable", "invalid_request", "review_unavailable", "approval_required",
        "compose_deployment_failed", "not_applied", "staging_cleanup_failed",
        ImageBuildFailureKinds.BuildFailed,
        ImageBuildFailureKinds.PolicyBlocked,
        ImageBuildFailureKinds.Timeout
    };

    private static readonly IReadOnlySet<string> FailureKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        ImageBuildFailureKinds.BuildFailed,
        ImageBuildFailureKinds.PolicyBlocked,
        ImageBuildFailureKinds.Timeout
    };

    private static readonly IReadOnlySet<string> ServiceActions = new HashSet<string>(StringComparer.Ordinal)
    {
        "create", "created", "recreate", "recreated", "start", "started", "stop", "stopped",
        "remove", "removed", "restart", "restarted", "kept", "keep", "wait", "configure",
        "configured", "pull", "build"
    };

    private static readonly IReadOnlySet<string> ServiceStatuses = new HashSet<string>(StringComparer.Ordinal)
    {
        "running", "stopped", "created", "started", "removed", "missing", "failed",
        "blocked", "not_created", "restarted", "already_stopped", "configured"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static string ReviewPreview(ComposeReview review)
    {
        var counts = review.Rows
            .GroupBy(row => row.Outcome)
            .OrderBy(group => group.Key)
            .Select(group => $"{group.Key.ToString().ToLowerInvariant()}={group.Count()}");
        var services = string.Join(", ", review.Services.Select(service => service.Service));
        var lines = new List<string>
        {
            $"Review Compose Project '{review.ProjectName}': {review.Services.Count} service(s) [{services}]. Outcomes: {string.Join(", ", counts)}."
        };
        if (review.Engine is { } engine)
        {
            lines.Add($"Engine: {engine.Version} (minimum met: {engine.MeetsMinimumVersion}, probed: {engine.Probed}).");
            if (engine.MissingCapabilities.Count > 0)
                lines.Add($"Missing capabilities: {string.Join(", ", engine.MissingCapabilities)}.");
        }
        if (review.Inventory is { } inventory)
        {
            lines.Add($"Inventory: {inventory.Containers} container(s), {inventory.Volumes} volume(s), {inventory.Networks} network(s), {inventory.Images} image(s); available: {inventory.Available}.");
        }
        if (review.Plan is { } plan)
        {
            lines.Add($"Plan ({plan.Operation}): " + string.Join(", ", plan.Entries.Select(entry =>
                $"{entry.Service}={entry.Action} ({entry.Reason})")));
        }
        foreach (var service in review.Services)
        {
            lines.Add(
                $"- service {service.Service}: image={service.Image}, container={service.ContainerName ?? "(default)"}, " +
                $"ports=[{string.Join(", ", service.Ports)}], env names=[{string.Join(", ", service.EnvironmentVariables)}], volumes={service.VolumeCount}");
        }
        foreach (var row in review.Rows.Where(row => row.Outcome != ComposeReviewOutcome.Supported))
        {
            var service = string.IsNullOrWhiteSpace(row.Service) ? "project" : row.Service;
            lines.Add($"- {service} {row.Setting}: {row.Outcome.ToString().ToLowerInvariant()} — {row.Message}");
        }
        return string.Join("\n", lines);
    }

    public static string Outcome(ComposeApplyOutcome outcome)
    {
        var projection = new
        {
            projectName = outcome.ProjectName,
            operation = outcome.Operation.ToString().ToLowerInvariant(),
            success = outcome.Success,
            failureReason = SafeFailureReason(outcome.FailureReason),
            failureKind = SafeFailureKind(outcome.FailureKind),
            services = outcome.Services.Select(service => new
            {
                service = service.Service,
                action = SafeValue(service.Action, ServiceActions, "operation"),
                status = SafeValue(service.Status, ServiceStatuses, "unknown"),
                failureKind = SafeFailureKind(service.FailureKind)
            }).ToList(),
            serviceCount = outcome.Services.Count,
            createdResourceCount = outcome.CreatedResources.Count,
            retainedResourceCount = outcome.RetainedResources.Count,
            createdResources = SafeResourceNames(outcome.CreatedResources, outcome),
            retainedResources = SafeResourceNames(outcome.RetainedResources, outcome)
        };
        return JsonSerializer.Serialize(projection, JsonOptions);
    }

    private static IReadOnlyList<string> SafeResourceNames(
        IReadOnlyList<string> resources,
        ComposeApplyOutcome outcome)
    {
        var anchors = new List<string> { outcome.ProjectName };
        anchors.AddRange(outcome.Services.Select(service => service.Service));
        var result = new List<string>();
        foreach (var resource in resources)
        {
            if (string.IsNullOrWhiteSpace(resource))
                continue;
            var separator = resource.IndexOf(':', StringComparison.Ordinal);
            var kind = separator > 0 ? resource[..separator] : "resource";
            var name = separator > 0 ? resource[(separator + 1)..] : resource;
            var safe = name.Length > 0
                && anchors.Any(anchor => !string.IsNullOrWhiteSpace(anchor)
                    && name.Contains(anchor, StringComparison.OrdinalIgnoreCase));
            result.Add(safe ? $"{kind}:{name}" : $"{kind}:<redacted>");
        }
        return result;
    }

    private static string? SafeFailureReason(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : SafeValue(value, FailureReasons, "operation_failed");

    private static string? SafeFailureKind(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : SafeValue(value, FailureKinds, ImageBuildFailureKinds.BuildFailed);

    private static string SafeValue(string? value, IReadOnlySet<string> allowed, string fallback) =>
        value is not null && allowed.Contains(value) ? value : fallback;

    public static string Failure(string reason, string message) =>
        JsonSerializer.Serialize(new
        {
            success = false,
            failureReason = reason,
            message
        }, JsonOptions);
}
