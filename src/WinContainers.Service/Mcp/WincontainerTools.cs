using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;
using WinContainers.Service.Templates;

namespace WinContainers.Service.Mcp;

/// <summary>
/// MCP tools that expose the Wincontainer runtime (wslc) to AI coders.
/// Each tool wraps an IWslcDriver method with typed parameters and descriptions
/// so that AI clients can discover and invoke them directly.
/// </summary>
[McpServerToolType]
public class WincontainerTools
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record SessionContextPayload(
        string SessionId,
        string SessionName,
        bool VisibleInUi,
        bool AdminSession,
        string? Warning = null);

    private sealed record ToolEnvelope(
        SessionContextPayload Session,
        string Tool,
        bool Success,
        string? Result = null,
        string? Guidance = null,
        object? Validation = null,
        object? Failure = null);

    private static SessionContextPayload BuildSessionContext()
    {
        var sessionId = Environment.GetEnvironmentVariable("COPILOT_SESSION_ID") ?? "unknown";
        var sessionName = Environment.GetEnvironmentVariable("COPILOT_SESSION_NAME") ?? "unknown";
        var isAdmin = string.Equals(Environment.GetEnvironmentVariable("WINCONTAINER_ADMIN_SESSION"), "true", StringComparison.OrdinalIgnoreCase);
        var isVisible = !string.Equals(Environment.GetEnvironmentVariable("WINCONTAINER_HIDDEN_SESSION"), "true", StringComparison.OrdinalIgnoreCase);
        var warning = !isVisible && !isAdmin
            ? "Warning: target session is hidden and non-admin. Deploy actions can be easy to miss in this session."
            : null;
        return new SessionContextPayload(sessionId, sessionName, isVisible, isAdmin, warning);
    }

    private static string Wrap(
        string tool,
        bool success,
        string? result = null,
        string? guidance = null,
        object? validation = null,
        object? failure = null)
    {
        var payload = new ToolEnvelope(
            BuildSessionContext(),
            tool,
            success,
            result,
            guidance,
            validation,
            failure);
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static bool IsWslcError(string response) =>
        response.StartsWith("wslc error (", StringComparison.OrdinalIgnoreCase) ||
        response.StartsWith("Validation error:", StringComparison.OrdinalIgnoreCase);

    private static string SafeDisplayValue(string value)
    {
        var sanitized = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (sanitized.Length == 0)
        {
            return "(not specified)";
        }

        return sanitized.Length <= 128 ? sanitized : sanitized[..128] + "…";
    }

    /// <summary>
    /// Rejects blank identifiers at the MCP boundary. Throwing (rather than returning
    /// a string) lets the MCP SDK surface the failure as a rejected promise, which is
    /// the idiomatic error model and avoids silent success / orphaned resources when
    /// an empty value would otherwise be forwarded verbatim to wslc.
    /// </summary>
    private static string RequireNonEmpty(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"A non-empty {label} is required.", label);
        }

        return value!;
    }

    private static int CountDelimitedValues(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? 0
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

    private static string BuildRedeployDisplaySummary(
        string webContainerId,
        string image,
        string? name,
        string? ports,
        string? volumes,
        string? env,
        string? network)
    {
        var environmentState = CountDelimitedValues(env) > 0 ? "supplied" : "not supplied";
        var nameState = string.IsNullOrWhiteSpace(name) ? "not supplied" : "supplied";
        var networkState = string.IsNullOrWhiteSpace(network) ? "not supplied" : "supplied";

        return
            $"Redeploy web container '{SafeDisplayValue(webContainerId)}' with replacement image '{SafeDisplayValue(image)}' " +
            $"(ports: {CountDelimitedValues(ports)}; volumes: {CountDelimitedValues(volumes)}; " +
            $"environment {environmentState}; name {nameState}; network {networkState}).";
    }

    private static string WithSessionWarningPrefixIfNeeded(string tool, string response)
    {
        var session = BuildSessionContext();
        if (session.Warning is null)
            return Wrap(tool, !IsWslcError(response), response);

        return Wrap(tool, !IsWslcError(response), response, guidance: session.Warning);
    }

    private static async Task<(bool Allowed, string? Response)> RequestHumanApprovalAsync(
        string toolName,
        string displaySummary,
        McpServer server,
        CancellationToken ct,
        bool alwaysElicit = false)
    {
        if (!alwaysElicit && !McpDestructiveConfirmationPolicy.Enabled)
        {
            return (true, null);
        }

        if (server.ClientCapabilities?.Elicitation?.Form is null)
        {
            return (false, Wrap(
                toolName,
                false,
                "Destructive action is blocked because the MCP client does not support elicitation.",
                guidance: "Run this action from an MCP client that supports in-request human elicitation.",
                failure: new { reason = "elicitation_unsupported" }));
        }

        try
        {
            var session = BuildSessionContext();
            var message =
                $"{displaySummary}\n\n" +
                $"Session: {session.SessionName} ({(session.VisibleInUi ? "visible" : "hidden")}, " +
                $"{(session.AdminSession ? "administrator" : "non-administrator")})\n" +
                $"Session ID: {session.SessionId}";

            if (!string.IsNullOrWhiteSpace(session.Warning))
            {
                message += $"\n\n{session.Warning}";
            }

            var result = await server.ElicitAsync(
                new ElicitRequestParams
                {
                    Message = message,
                    RequestedSchema = new ElicitRequestParams.RequestSchema
                    {
                        Properties =
                        {
                            ["Allow"] = new ElicitRequestParams.UntitledSingleSelectEnumSchema
                            {
                                Enum = ["allow", "deny"]
                            }
                        },
                        Required = ["Allow"]
                    }
                },
                ct);
            ct.ThrowIfCancellationRequested();

            if (string.Equals(result.Action, "accept", StringComparison.Ordinal) &&
                result.Content is not null &&
                result.Content.TryGetValue("Allow", out var allowValue) &&
                allowValue.ValueKind == JsonValueKind.String &&
                string.Equals(allowValue.GetString(), "allow", StringComparison.Ordinal))
            {
                return (true, null);
            }

            return (false, Wrap(
                toolName,
                false,
                "Destructive action was not approved.",
                failure: new { reason = "human_approval_denied" }));
        }
        catch (InvalidOperationException) when (!ct.IsCancellationRequested)
        {
            return (false, Wrap(
                toolName,
                false,
                "Destructive action is blocked because human elicitation failed.",
                guidance: "Run this action from an MCP client that supports in-request human elicitation.",
                failure: new { reason = "elicitation_unavailable" }));
        }
        catch (McpException) when (!ct.IsCancellationRequested)
        {
            return (false, Wrap(
                toolName,
                false,
                "Destructive action is blocked because human elicitation failed.",
                guidance: "Run this action from an MCP client that supports in-request human elicitation.",
                failure: new { reason = "elicitation_unavailable" }));
        }
    }
    private sealed record ComposeMcpServiceStatus(
        string Service,
        string State,
        string? ContainerId,
        string? ContainerName);

    private sealed record ComposeMcpProjectStatus(
        string ProjectName,
        IReadOnlyList<ComposeMcpServiceStatus> Services);

    private sealed record ComposeMcpServiceOutcome(
        string Service,
        string Action,
        string Status,
        string? ContainerId,
        string? Error,
        string? FailureKind);

    private sealed record ComposeMcpMutationOutcome(
        string ProjectName,
        ComposeOperation Operation,
        bool Success,
        string? FailureReason,
        string? FailureKind,
        string? Message,
        IReadOnlyList<ComposeMcpServiceOutcome> Services,
        IReadOnlyList<string> CreatedResources,
        IReadOnlyList<string> RetainedResources);

    private static ComposeMcpProjectStatus ProjectComposeStatus(ComposeProjectStatus status) =>
        new(
            status.ProjectName,
            status.Services.Select(service => new ComposeMcpServiceStatus(
                service.Service,
                service.State,
                service.ContainerId,
                service.ContainerName)).ToList());

    private static string SerializeComposeStatus(ComposeProjectStatus status) =>
        JsonSerializer.Serialize(ProjectComposeStatus(status), JsonOptions);

    private static string SerializeComposeStatuses(IReadOnlyList<ComposeProjectStatus> statuses) =>
        JsonSerializer.Serialize(statuses.Select(ProjectComposeStatus).ToList(), JsonOptions);

    private static string SerializeComposeApprovalReview(ComposeReview review, ComposeOperation operation) =>
        JsonSerializer.Serialize(
            new
            {
                projectName = review.ProjectName,
                configHash = review.ConfigHash,
                operation = operation.ToString(),
                profiles = review.Profiles,
                services = review.Services,
                rows = review.Rows.Select(row => new
                {
                    row.Service,
                    row.Setting,
                    row.Outcome,
                    row.Message
                }),
                engine = review.Engine,
                inventory = review.Inventory,
                plan = review.Plan
            },
            JsonOptions);

    private static string SerializeComposeOutcome(ComposeApplyOutcome outcome) =>
        JsonSerializer.Serialize(
            new ComposeMcpMutationOutcome(
                outcome.ProjectName,
                outcome.Operation,
                outcome.Success,
                outcome.FailureReason,
                outcome.FailureKind,
                outcome.Message,
                outcome.Services.Select(service => new ComposeMcpServiceOutcome(
                    service.Service,
                    service.Action,
                    service.Status,
                    service.ContainerId,
                    service.Error,
                    service.FailureKind)).ToList(),
                outcome.CreatedResources,
                outcome.RetainedResources),
            JsonOptions);

    private static async Task<string> ApplyComposeMutationAsync(
        string toolName,
        string projectName,
        ComposeOperation operation,
        IReadOnlyList<string>? profiles,
        IComposeProjectService compose,
        McpServer server,
        CancellationToken ct)
    {
        RequireNonEmpty(projectName, "Compose Project name");
        var selectedProfiles = ComposeProfiles.NormalizeSelection(profiles);
        var review = await compose.ReviewAsync(projectName, operation, selectedProfiles, ct);
        if (review is null)
        {
            return Wrap(
                toolName,
                false,
                "Compose Project was not found.",
                failure: new { reason = "project_not_found" });
        }

        // Compose mutation approval is intentionally independent of the general destructive
        // confirmation switch. The human must approve this exact, value-free review before a
        // review token can reach the shared facade.
        var approval = await RequestHumanApprovalAsync(
            toolName,
            $"Approve {toolName} for this redacted Compose Compatibility Review:\n{SerializeComposeApprovalReview(review, operation)}",
            server,
            ct,
            alwaysElicit: true);
        if (!approval.Allowed)
            return approval.Response!;

        ct.ThrowIfCancellationRequested();
        var outcome = await compose.ApplyAsync(projectName, operation, review.ReviewToken, selectedProfiles, ct);
        return Wrap(
            toolName,
            outcome.Success,
            SerializeComposeOutcome(outcome),
            failure: outcome.Success ? null : new { reason = outcome.FailureReason ?? "compose_operation_failed" });
    }

    [McpServerTool, Description("List saved Compose Projects and redacted service status. Read-only; no approval or Compose file input is accepted.")]
    public static async Task<string> ListStacks(
        IComposeProjectService compose,
        CancellationToken ct)
    {
        var statuses = await compose.ListStatusAsync(ct);
        return Wrap("list_stacks", true, SerializeComposeStatuses(statuses));
    }

    [McpServerTool, Description("Show redacted status for one saved Compose Project. Read-only; no approval or Compose file input is accepted.")]
    public static async Task<string> ComposePs(
        [Description("Saved Compose Project name")] string projectName,
        IComposeProjectService compose,
        CancellationToken ct)
    {
        RequireNonEmpty(projectName, "Compose Project name");
        var status = await compose.GetStatusAsync(projectName, ct);
        return status is null
            ? Wrap("compose_ps", false, "Compose Project was not found.", failure: new { reason = "project_not_found" })
            : Wrap("compose_ps", true, SerializeComposeStatus(status));
    }

    [McpServerTool, Description("Bring up a saved Compose Project through its redacted Compatibility Review. Requires explicit Allow/Deny approval; inline YAML and paths are not accepted.")]
    public static Task<string> ComposeUp(
        [Description("Saved Compose Project name")] string projectName,
        [Description("Optional Compose profiles to activate")] IReadOnlyList<string>? profiles = null,
        IComposeProjectService compose = null!,
        McpServer server = null!,
        CancellationToken ct = default) =>
        ApplyComposeMutationAsync("compose_up", projectName, ComposeOperation.Up, profiles, compose, server, ct);

    [McpServerTool, Description("Tear down containers and networks for a saved Compose Project through its redacted Compatibility Review. Requires explicit Allow/Deny approval; inline YAML and paths are not accepted.")]
    public static Task<string> ComposeDown(
        [Description("Saved Compose Project name")] string projectName,
        [Description("Optional Compose profiles to activate")] IReadOnlyList<string>? profiles = null,
        IComposeProjectService compose = null!,
        McpServer server = null!,
        CancellationToken ct = default) =>
        ApplyComposeMutationAsync("compose_down", projectName, ComposeOperation.Down, profiles, compose, server, ct);

    [McpServerTool, Description("Restart the applied configuration of a saved Compose Project through its redacted Compatibility Review. Requires explicit Allow/Deny approval; inline YAML and paths are not accepted.")]
    public static Task<string> ComposeRestart(
        [Description("Saved Compose Project name")] string projectName,
        IComposeProjectService compose,
        McpServer server,
        CancellationToken ct) =>
        ApplyComposeMutationAsync("compose_restart", projectName, ComposeOperation.Restart, null, compose, server, ct);

    // ── Container lifecycle ──────────────────────────────────────────

    [McpServerTool, Description("List all containers managed by the runtime. Returns JSON output from wslc.")]
    public static async Task<string> ListContainers(IWslcDriver driver, CancellationToken ct)
        => await driver.GetContainersAsync(ct);

    [McpServerTool, Description("Run (create + start) a new container from an image, optionally attached to a named network. Supports a custom command/entrypoint override.")]
    public static async Task<string> RunContainer(
        [Description("Image name, e.g. 'ubuntu:latest' or 'myapp:1.0'")] string image,
        [Description("Optional container name")] string? name = null,
        [Description("Comma-separated port mappings, e.g. '80:80,8080:80/tcp'")] string? ports = null,
        [Description("Comma-separated volume mounts, e.g. '/host:/container,/data:/data'")] string? volumes = null,
        [Description("Comma-separated environment variables, e.g. 'KEY1=val1,KEY2=val2'")] string? env = null,
        [Description("Optional network name to attach the container to, e.g. 'famnet'")] string? network = null,
        [Description("Optional override for the container's entrypoint executable (maps to wslc --entrypoint)")] string? entrypoint = null,
        [Description("Optional command to run inside the container, e.g. 'sleep 30' (maps to the wslc run command argument)")] string? command = null,
        IWslcDriver driver = null!,
        CancellationToken ct = default)
    {
        var portConversion = PortBindingConverter.ConvertLocalOnly(
            ports?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (!portConversion.Success)
            return Wrap("run_container", false, $"Validation error: {portConversion.Error}");

        var volumeList = volumes?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var runResult = await driver.RunContainerAsync(
            image, name,
            portConversion.Bindings,
            volumeList,
            env?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            ct,
            network,
            entrypoint,
            command);

        if (IsWslcError(runResult))
        {
            var errorText = runResult;
            if (runResult.Contains("mount", StringComparison.OrdinalIgnoreCase) && runResult.Contains("limit", StringComparison.OrdinalIgnoreCase))
                errorText += " Guidance: host mount limit reached. Remove unused bind mounts or switch to named volumes.";
            if (runResult.Contains("image", StringComparison.OrdinalIgnoreCase) && runResult.Contains("not found", StringComparison.OrdinalIgnoreCase))
                errorText += " Guidance: image can be stale or missing. Pull or load the image again, then redeploy.";
            return WithSessionWarningPrefixIfNeeded("run_container", errorText);
        }

        // Persist the recreation data immediately after WSLC creates the container.
        // The optional in-container health probe can fail when the image has no wget or curl.
        if (!string.IsNullOrWhiteSpace(name))
        {
            ContainerConfigStore.SaveConfig(name!, new ContainerRunConfig
            {
                Image = image,
                Ports = portConversion.Bindings.ToList(),
                Volumes = volumeList?.ToList() ?? [],
                Env = env?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [],
                Network = network,
                Entrypoint = entrypoint,
                Command = command,
                AllowLocalNetworkAccess = false
            });
        }

        var target = string.IsNullOrWhiteSpace(name) ? image : name!;
        // Poll the real container state until it settles. A freshly started
        // short-lived container (e.g. node:20) can report Running:true at the
        // instant of inspection and then exit a moment later, so wait until the
        // state stops transitioning before reporting Status/Running/ExitCode.
        var inspectResult = string.Empty;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(attempt == 0 ? 0 : 300, ct);
            inspectResult = await driver.InspectContainerAsync(target, ct);
            if (IsWslcError(inspectResult))
                break;

            var state = TryGetContainerState(inspectResult);
            if (state.HasState && !state.Running)
            {
                // Container has exited or stopped — state is final.
                break;
            }

            if (state.HasState && state.Running && attempt >= 5)
            {
                // Running now and still running after the probe window — a
                // genuinely long-lived container (e.g. sleep 300). State is stable.
                break;
            }
        }

        var logsResult = await driver.GetContainerLogsAsync(target, 120, ct);

        // WSLC inspect omits Mounts even when the volume is attached; inject the
        // real mounts recorded at creation time so the response reflects reality.
        inspectResult = EnrichInspectWithMounts(inspectResult);
        var reachable = "unknown";
        if (!string.IsNullOrWhiteSpace(name))
        {
            var health = await driver.ExecShellAsync(
                name!,
                BuildHealthProbeCommand(ResolveHealthProbePort(ports)),
                ct: ct);
            reachable = IsWslcError(health) ? "unavailable" : "reachable";
        }

        // Parse the inspect JSON so the validation object carries structured state
        // instead of an escaped JSON string (Defect 4: keep responses object-typed).
        object inspectParsed = inspectResult;
        try
        {
            using var doc = JsonDocument.Parse(inspectResult);
            inspectParsed = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Leave as the raw string when the driver did not return valid JSON.
        }

        var validation = new
        {
            containerState = inspectParsed,
            portMapping = inspectParsed,
            httpHealth = reachable
        };

        var finalState = TryGetContainerState(inspectResult);
        if (finalState.HasState && !finalState.Running)
        {
            var failure = new
            {
                reason = "Container exited during startup validation.",
                containerToImageMapping = inspectParsed,
                finalLogs = logsResult
            };
            return Wrap("run_container", false, runResult, validation: validation, failure: failure);
        }

        return Wrap("run_container", true, runResult, validation: validation);
    }

    private static int ResolveHealthProbePort(string? ports)
    {
        if (!string.IsNullOrWhiteSpace(ports))
        {
            foreach (var entry in ports.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (PortBindingConverter.TryParse(entry, out _, out var containerPort, out var protocol, out _)
                    && (string.IsNullOrWhiteSpace(protocol) || string.Equals(protocol, "tcp", StringComparison.OrdinalIgnoreCase))
                    && containerPort is >= 1 and <= 65535)
                {
                    return containerPort;
                }
            }
        }

        return 80;
    }

    private static string BuildHealthProbeCommand(int containerPort)
    {
        var port = containerPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var url = $"http://127.0.0.1:{port}/";
        return $"wget -qO- '{url}' || curl -fsS '{url}'";
    }

    private static (bool HasState, bool Running, string? Status, int? ExitCode) TryGetContainerState(string inspectJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(inspectJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                if (root.GetArrayLength() == 0)
                    return (false, false, null, null);
                root = root[0];
            }

            if (!root.TryGetProperty("State", out var state) || state.ValueKind != JsonValueKind.Object)
                return (false, false, null, null);

            var running = false;
            if (state.TryGetProperty("Running", out var runningProp) && runningProp.ValueKind == JsonValueKind.True)
                running = true;

            string? status = null;
            if (state.TryGetProperty("Status", out var statusProp) && statusProp.ValueKind == JsonValueKind.String)
                status = statusProp.GetString();

            int? exitCode = null;
            if (state.TryGetProperty("ExitCode", out var exitProp) && exitProp.ValueKind == JsonValueKind.Number)
                exitCode = exitProp.GetInt32();

            return (true, running, status, exitCode);
        }
        catch (JsonException)
        {
            return (false, false, null, null);
        }
    }

    [McpServerTool, Description("Start a stopped container by ID or name.")]
    public static async Task<string> StartContainer(
        [Description("Container ID or name")] string id,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(id, "container id");
        return await driver.StartContainerAsync(id, ct);
    }

    [McpServerTool, Description("Stop a running container by ID or name.")]
    public static async Task<string> StopContainer(
        [Description("Container ID or name")] string id,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(id, "container id");
        return await driver.StopContainerAsync(id, ct);
    }

    [McpServerTool, Description("Restart a container by ID or name using the typed WSLC restart command. Non-destructive lifecycle action: no Allow/Deny elicitation is required. If the installed WSLC engine does not support `container restart`, returns a structured unsupported capability failure.")]
    public static async Task<string> RestartContainer(
        [Description("Container ID or name")] string id,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(id, "container id");

        WslcCapabilities? capabilities = null;
        try
        {
            capabilities = await driver.ProbeCapabilitiesAsync(ct);
        }
        catch (Exception ex) when (ex is NotSupportedException or NotImplementedException)
        {
            // Fall through to the typed command so the driver can report the real engine response.
        }

        if (capabilities is not null
            && !capabilities.Supports(WslcCapabilityNames.ContainerRestart))
        {
            return Wrap(
                "restart_container",
                false,
                "Container restart is not supported by the installed WSLC engine (`wslc container restart` is unavailable).",
                guidance: "Update WSLC to a version that supports `wslc container restart`, or stop and start the container instead.",
                failure: new { reason = "unsupported_engine_capability", container = SafeDisplayValue(id) });
        }

        string result;
        try
        {
            result = await driver.RestartContainerAsync(id, ct);
        }
        catch (NotSupportedException ex)
        {
            return Wrap(
                "restart_container",
                false,
                $"Container restart is not supported by the installed WSLC engine: {SafeDisplayValue(ex.Message)}",
                guidance: "Update WSLC to a version that supports `wslc container restart`, or stop and start the container instead.",
                failure: new { reason = "unsupported_engine_capability", container = SafeDisplayValue(id) });
        }

        if (IsWslcError(result)
            || result.TrimStart().StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
        {
            if (IsUnsupportedRestartResponse(result))
            {
                return Wrap(
                    "restart_container",
                    false,
                    result,
                    guidance: "The installed WSLC engine does not support `wslc container restart`. Update WSLC or stop and start the container instead.",
                    failure: new { reason = "unsupported_engine_capability", container = SafeDisplayValue(id) });
            }

            return Wrap(
                "restart_container",
                false,
                result,
                guidance: "Check the container ID or name and the runtime state, then try again.",
                failure: new { reason = "restart_failed", container = SafeDisplayValue(id) });
        }

        return result;
    }

    private static bool IsUnsupportedRestartResponse(string response) =>
        response.Contains("unknown command", StringComparison.OrdinalIgnoreCase)
        || response.Contains("unrecognized command", StringComparison.OrdinalIgnoreCase)
        || response.Contains("unsupported", StringComparison.OrdinalIgnoreCase)
        || response.Contains("not supported", StringComparison.OrdinalIgnoreCase)
        || response.Contains("no such command", StringComparison.OrdinalIgnoreCase)
        || response.Contains("invalid command", StringComparison.OrdinalIgnoreCase);

    [McpServerTool, Description("Remove (delete) a container by ID or name. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation before execution.")]
    public static async Task<string> RemoveContainer(
        [Description("Container ID or name")] string id,
        IWslcDriver driver,
        McpServer server,
        CancellationToken ct,
        [Description("Set true to confirm destructive action for DB-related resources.")] bool confirmDestructive = false,
        [Description("Set true to force-remove a running container (stops it, then removes it).")] bool force = false)
    {
        RequireNonEmpty(id, "container id");
        if (id.Contains("db", StringComparison.OrdinalIgnoreCase) && !confirmDestructive)
        {
            return Wrap(
                "remove_container",
                false,
                "Blocked destructive action on DB-related resource.",
                guidance: "Re-run with confirmDestructive=true after you confirm this is intended.");
        }

        var confirmation = await RequestHumanApprovalAsync(
            "remove_container",
            $"Remove container '{SafeDisplayValue(id)}'{(force ? " (force)" : string.Empty)}.",
            server,
            ct);
        if (!confirmation.Allowed)
        {
            return confirmation.Response!;
        }

        ct.ThrowIfCancellationRequested();
        var result = await driver.RemoveContainerAsync(id, force, ct);
        return WithSessionWarningPrefixIfNeeded("remove_container", result);
    }

    [McpServerTool, Description("Inspect a container and return detailed configuration and status information.")]
    public static async Task<string> InspectContainer(
        [Description("Container ID or name")] string id,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(id, "container id");
        var inspect = await driver.InspectContainerAsync(id, ct);
        return EnrichInspectWithMounts(inspect);
    }

    /// <summary>
    /// WSLC's <c>container inspect</c> does not populate <c>Mounts</c> even though
    /// the volume is genuinely attached (data persists across container recreation).
    /// We recover the real mounts from <see cref="ContainerConfigStore"/>, which
    /// records them at creation time, and inject them so callers can see what is
    /// actually mounted. We only enrich when WSLC returned no mounts of its own.
    /// </summary>
    private static string EnrichInspectWithMounts(string inspectJson)
    {
        if (string.IsNullOrWhiteSpace(inspectJson) || IsWslcError(inspectJson))
            return inspectJson;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(inspectJson);
        }
        catch (JsonException)
        {
            return inspectJson;
        }

        if (root is null)
            return inspectJson;

        JsonNode containerNode = root;
        if (root is JsonArray array)
        {
            if (array.Count == 0)
                return inspectJson;
            containerNode = array[0]!;
        }

        var nameNode = containerNode["Name"];
        var name = nameNode?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
            return inspectJson;
        name = name.TrimStart('/');

        var config = ContainerConfigStore.LoadConfig(name);
        if (config?.Volumes is null || config.Volumes.Count == 0)
            return inspectJson;

        // Leave WSLC's own mounts untouched when present.
        if (containerNode["Mounts"] is JsonArray existing && existing.Count > 0)
            return inspectJson;

        var mounts = new JsonArray();
        foreach (var entry in config.Volumes)
        {
            var parts = entry.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2)
                continue;

            var source = parts[0];
            var target = parts[1];
            var mode = parts.Length >= 3 ? parts[2] : string.Empty;
            var isBind = source.Contains('/') || (source.Contains(':', StringComparison.Ordinal) && !source.EndsWith(':'));
            var readOnly = string.Equals(mode, "ro", StringComparison.OrdinalIgnoreCase);

            mounts.Add(new JsonObject
            {
                ["Type"] = isBind ? "bind" : "volume",
                ["Source"] = source,
                ["Target"] = target,
                ["ReadOnly"] = readOnly,
                ["Mode"] = mode
            });
        }

        containerNode["Mounts"] = mounts;
        return root.ToJsonString();
    }

    [McpServerTool, Description("Execute a command inside a running container and return its output.")]
    public static async Task<string> ExecCommand(
        [Description("Container ID or name")] string id,
        [Description("Command to run inside the container, e.g. 'ls -la /app'")] string command,
        [Description("If true, run the command through a shell (e.g. bash -c)")] bool useShell = false,
        [Description("Shell to use when useShell is true, e.g. '/bin/bash'")] string? shell = null,
        IWslcDriver driver = null!,
        CancellationToken ct = default)
    {
        RequireNonEmpty(id, "container id");
        if (useShell)
            return await driver.ExecShellAsync(id, command, shell, ct);
        return await driver.ExecCommandAsync(id, command, ct);
    }

    private const int MaxContainerFileWriteBytes = 1024 * 1024;

    private const int MaxExecCommandLineChars = 30000;

    private const int ContainerFileWriteChunkChars = 24 * 1024;

    private const string ContainerFileWriteOkMarker = "WINCONTAINER_WRITE_OK";

    private const string ContainerFileWriteFailedMarker = "WINCONTAINER_WRITE_FAILED";

    private const string ContainerFileWriteTargetDirectoryMarker = "WINCONTAINER_WRITE_FAILED_TARGET_DIRECTORY";

    private const string ContainerFileWriteTargetNotFileMarker = "WINCONTAINER_WRITE_FAILED_TARGET_NOT_FILE";

    private const string ContainerFileWriteMissingDirectoryMarker = "WINCONTAINER_WRITE_FAILED_MISSING_DIR";

    private const string ContainerFileWriteMkdirMarker = "WINCONTAINER_WRITE_FAILED_MKDIR";

    private const string ContainerFileWriteBackupMarker = "WINCONTAINER_WRITE_FAILED_BACKUP";

    private const string ContainerFileWriteStageMarker = "WINCONTAINER_WRITE_FAILED_WRITE";

    private const string ContainerFileWriteModeMarker = "WINCONTAINER_WRITE_FAILED_MODE";

    private const string ContainerFileWriteOwnershipMarker = "WINCONTAINER_WRITE_FAILED_OWNERSHIP";

    private const string ContainerFileWriteMoveMarker = "WINCONTAINER_WRITE_FAILED_MOVE";

    private sealed record ResolvedContainerTarget(string Id, string Name);

    /// <summary>
    /// Rejects paths that could escape the intended file or be reinterpreted by the shell.
    /// The path itself is always shell-quoted when it is embedded in a script.
    /// </summary>
    private static string? ValidateContainerFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "path is required.";
        }

        if (!path.StartsWith('/'))
        {
            return "path must be an absolute path inside the container (starting with '/').";
        }

        if (path.Length > 4096)
        {
            return "path is longer than the 4096 character limit.";
        }

        if (path.EndsWith('/'))
        {
            return "path must name a file, not a directory.";
        }

        if (path.Any(char.IsControl))
        {
            return "path must not contain control characters.";
        }

        if (path.Split('/').Any(segment => segment == ".."))
        {
            return "path traversal ('..') is not allowed.";
        }

        return null;
    }

    /// <summary>
    /// Resolves an id/name through inspect and refuses ambiguous references or containers
    /// that are not running. wslc inspect returns an array when a short id matches several
    /// containers, so more than one entry is treated as ambiguous rather than picking one.
    /// </summary>
    private static (ResolvedContainerTarget? Target, string? Error) ResolveRunningContainer(string requested, string inspectJson)
    {
        if (IsWslcError(inspectJson))
        {
            return (null, inspectJson);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(inspectJson);
        }
        catch (JsonException)
        {
            return (null, "Container resolution failed: the runtime returned invalid inspect output.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var count = root.GetArrayLength();
                if (count == 0)
                {
                    return (null, $"Container '{SafeDisplayValue(requested)}' was not found.");
                }

                if (count > 1)
                {
                    return (null, $"Container reference '{SafeDisplayValue(requested)}' is ambiguous: it matched {count} containers. Use an exact container name or full container ID.");
                }

                root = root[0];
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "Container resolution failed: the runtime returned unexpected inspect output.");
            }

            var id = root.TryGetProperty("Id", out var idValue) && idValue.ValueKind == JsonValueKind.String
                ? idValue.GetString()
                : null;
            var nameValue = root.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString()
                : null;
            var name = string.IsNullOrWhiteSpace(nameValue) ? requested : nameValue!.TrimStart('/');

            var running = root.TryGetProperty("State", out var state)
                && state.ValueKind == JsonValueKind.Object
                && state.TryGetProperty("Running", out var runningValue)
                && runningValue.ValueKind == JsonValueKind.True;
            if (!running)
            {
                return (null, $"Container '{SafeDisplayValue(name)}' is not running. Start it before writing files.");
            }

            return (new ResolvedContainerTarget(string.IsNullOrWhiteSpace(id) ? requested : id!, name), null);
        }
    }

    private static string BuildContainerFileStageScript(
        string path,
        string directory,
        string temporaryPath,
        bool createDirectories,
        bool backup)
    {
        var quotedPath = WslcCommands.ShellQuote(path);
        var quotedDirectory = WslcCommands.ShellQuote(directory);
        var quotedTemporaryPath = WslcCommands.ShellQuote(temporaryPath);
        var commands = new List<string>
        {
            $"if [ -d {quotedPath} ]; then echo {ContainerFileWriteTargetDirectoryMarker}; exit 1; fi;",
            $"if [ -e {quotedPath} ] && [ ! -f {quotedPath} ]; then echo {ContainerFileWriteTargetNotFileMarker}; exit 1; fi;"
        };

        if (createDirectories)
        {
            commands.Add($"mkdir -p {quotedDirectory} || {{ echo {ContainerFileWriteMkdirMarker}; exit 1; }};");
        }
        else
        {
            commands.Add($"if [ ! -d {quotedDirectory} ]; then echo {ContainerFileWriteMissingDirectoryMarker}; exit 1; fi;");
        }

        if (backup)
        {
            commands.Add($"if [ -e {quotedPath} ]; then cp -p {quotedPath} {WslcCommands.ShellQuote(path + ".bak")} || {{ echo {ContainerFileWriteBackupMarker}; exit 1; }}; fi;");
        }

        commands.Add($"umask 077; : > {quotedTemporaryPath} || {{ echo {ContainerFileWriteStageMarker}; exit 1; }};");

        return string.Join(" ", commands);
    }

    private static string BuildContainerFileChunkScript(string temporaryPath, string chunk)
    {
        var quotedTemporaryPath = WslcCommands.ShellQuote(temporaryPath);
        return $"printf '%s' {WslcCommands.ShellQuote(chunk)} | base64 -d >> {quotedTemporaryPath} || {{ rm -f {quotedTemporaryPath}; exit 1; }}";
    }

    private static string BuildContainerFileCommitScript(string path, string temporaryPath)
    {
        var quotedPath = WslcCommands.ShellQuote(path);
        var quotedTemporaryPath = WslcCommands.ShellQuote(temporaryPath);
        return
            $"if [ -d {quotedPath} ]; then rm -f {quotedTemporaryPath}; echo {ContainerFileWriteTargetDirectoryMarker}; exit 1; fi; " +
            $"if [ -e {quotedPath} ]; then " +
            $"chmod --reference={quotedPath} {quotedTemporaryPath} 2>/dev/null || {{ mode=$(stat -c '%a' {quotedPath}) && chmod \"$mode\" {quotedTemporaryPath}; }} || {{ rm -f {quotedTemporaryPath}; echo {ContainerFileWriteModeMarker}; exit 1; }}; " +
            $"chown --reference={quotedPath} {quotedTemporaryPath} 2>/dev/null || {{ owner=$(stat -c '%u:%g' {quotedPath}) && chown \"$owner\" {quotedTemporaryPath}; }} || {{ rm -f {quotedTemporaryPath}; echo {ContainerFileWriteOwnershipMarker}; exit 1; }}; " +
            "fi; " +
            $"mv -f {quotedTemporaryPath} {quotedPath} || {{ rm -f {quotedTemporaryPath}; echo {ContainerFileWriteMoveMarker}; exit 1; }}; " +
            $"echo {ContainerFileWriteOkMarker}";
    }

    private static int ResolveContainerFileChunkChars(string containerId, string temporaryPath)
    {
        var emptyChunkScript = BuildContainerFileChunkScript(temporaryPath, string.Empty);
        var overhead = WslcCommands.FormatCommandLine(WslcCommands.ContainerExecShell(containerId, emptyChunkScript, "/bin/sh")).Length;
        var available = MaxExecCommandLineChars - overhead;
        return available < 4 ? 0 : Math.Min(ContainerFileWriteChunkChars, available / 4 * 4);
    }

    private static (string Reason, string Message)? DescribeContainerFileWriteFailure(
        string path,
        string containerName,
        string output)
    {
        if (IsWslcError(output))
        {
            return ("write_failed", output);
        }

        if (!output.Contains(ContainerFileWriteFailedMarker, StringComparison.Ordinal))
        {
            return null;
        }

        if (output.Contains(ContainerFileWriteTargetDirectoryMarker, StringComparison.Ordinal))
        {
            return ("target_is_directory", $"File write failed: '{path}' in container '{containerName}' is an existing directory, not a file.");
        }

        if (output.Contains(ContainerFileWriteTargetNotFileMarker, StringComparison.Ordinal))
        {
            return ("target_not_regular_file", $"File write failed: '{path}' in container '{containerName}' exists and is not a regular file.");
        }

        if (output.Contains(ContainerFileWriteMissingDirectoryMarker, StringComparison.Ordinal))
        {
            return ("write_failed", $"File write failed: the parent directory of '{path}' does not exist in container '{containerName}'. Pass createDirectories=true to create it.");
        }

        if (output.Contains(ContainerFileWriteMkdirMarker, StringComparison.Ordinal))
        {
            return ("write_failed", $"File write failed: the parent directory of '{path}' could not be created in container '{containerName}'.");
        }

        if (output.Contains(ContainerFileWriteBackupMarker, StringComparison.Ordinal))
        {
            return ("write_failed", $"File write failed: the existing '{path}' could not be backed up in container '{containerName}'.");
        }

        if (output.Contains(ContainerFileWriteModeMarker, StringComparison.Ordinal))
        {
            return ("write_failed", $"File write failed: the permissions of the existing '{path}' could not be preserved in container '{containerName}'.");
        }

        if (output.Contains(ContainerFileWriteOwnershipMarker, StringComparison.Ordinal))
        {
            return ("write_failed", $"File write failed: the ownership of the existing '{path}' could not be preserved in container '{containerName}'.");
        }

        if (output.Contains(ContainerFileWriteMoveMarker, StringComparison.Ordinal))
        {
            return ("write_failed", $"File write failed: the staged file could not be moved into place at '{path}' in container '{containerName}'.");
        }

        return ("write_failed", $"File write failed inside container '{containerName}'. Runtime output: {SafeDisplayValue(output)}");
    }

    [McpServerTool, Description("Write or update a UTF-8 text file inside a running container. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation before execution. The container reference must resolve to exactly one running container, the path must be absolute with no '..' traversal, and content is limited to 1 MiB (1048576 bytes). Content is base64-encoded and staged to a temporary file in the target directory before being moved into place.")]
    public static async Task<string> WriteContainerFile(
        [Description("Container ID or name")] string id,
        [Description("Absolute path inside the container, e.g. '/usr/share/nginx/html/index.html'")] string path,
        [Description("UTF-8 text content to write. Maximum 1 MiB (1048576 bytes).")] string content,
        IWslcDriver driver,
        McpServer server,
        CancellationToken ct,
        [Description("Create missing parent directories inside the container (default false).")] bool createDirectories = false,
        [Description("Copy an existing file to '<path>.bak' before replacing it (default false).")] bool backup = false)
    {
        RequireNonEmpty(id, "container id");

        var pathError = ValidateContainerFilePath(path);
        if (pathError is not null)
        {
            return Wrap(
                "write_container_file",
                false,
                $"Validation error: {pathError}",
                failure: new { reason = "invalid_path", path = SafeDisplayValue(path ?? string.Empty) });
        }

        if (content is null)
        {
            return Wrap(
                "write_container_file",
                false,
                "Validation error: content is required.",
                failure: new { reason = "missing_content" });
        }

        var contentBytes = Encoding.UTF8.GetBytes(content);
        if (contentBytes.Length > MaxContainerFileWriteBytes)
        {
            return Wrap(
                "write_container_file",
                false,
                $"Validation error: content is {contentBytes.Length} bytes, which exceeds the {MaxContainerFileWriteBytes} byte (1 MiB) limit.",
                failure: new { reason = "content_too_large", bytes = contentBytes.Length, limitBytes = MaxContainerFileWriteBytes });
        }

        var inspect = await driver.InspectContainerAsync(id, ct);
        var (target, resolveError) = ResolveRunningContainer(id, inspect);
        if (target is null)
        {
            return Wrap(
                "write_container_file",
                false,
                resolveError,
                failure: new { reason = "container_unresolved", container = SafeDisplayValue(id) });
        }

        var directory = path[..path.LastIndexOf('/')];
        if (directory.Length == 0)
        {
            directory = "/";
        }

        var temporaryPath = $"{directory.TrimEnd('/')}/.wincontainer-{Guid.NewGuid():N}.tmp";
        var base64Content = Convert.ToBase64String(contentBytes);
        var chunkChars = ResolveContainerFileChunkChars(target.Id, temporaryPath);
        if (chunkChars == 0)
        {
            return Wrap(
                "write_container_file",
                false,
                "Validation error: the target path is too long for a chunked write.",
                failure: new { reason = "command_too_long", path = SafeDisplayValue(path) });
        }

        var chunkCount = (base64Content.Length + chunkChars - 1) / chunkChars;
        var scripts = new List<string>(chunkCount + 2)
        {
            BuildContainerFileStageScript(path, directory, temporaryPath, createDirectories, backup)
        };

        for (var offset = 0; offset < base64Content.Length; offset += chunkChars)
        {
            scripts.Add(BuildContainerFileChunkScript(
                temporaryPath,
                base64Content.Substring(offset, Math.Min(chunkChars, base64Content.Length - offset))));
        }

        scripts.Add(BuildContainerFileCommitScript(path, temporaryPath));

        foreach (var script in scripts)
        {
            if (WslcCommands.FormatCommandLine(WslcCommands.ContainerExecShell(target.Id, script, "/bin/sh")).Length > MaxExecCommandLineChars)
            {
                return Wrap(
                    "write_container_file",
                    false,
                    "Validation error: the write command would exceed the runtime command-line limit.",
                    failure: new { reason = "command_too_long", path = SafeDisplayValue(path) });
            }
        }

        var sha256 = Convert.ToHexString(SHA256.HashData(contentBytes)).ToLowerInvariant();
        var confirmation = await RequestHumanApprovalAsync(
            "write_container_file",
            $"Write {contentBytes.Length} bytes to '{SafeDisplayValue(path)}' in container '{target.Name}' (id: {SafeDisplayValue(target.Id)}). Content SHA-256: {sha256}. " +
            $"The content is staged in {chunkCount} chunk(s) beside the target and moved into place atomically; an existing file keeps its permissions and ownership." +
            (backup ? " An existing file is backed up to '<path>.bak' first." : string.Empty) +
            (createDirectories ? " Missing parent directories are created." : string.Empty),
            server,
            ct);
        if (!confirmation.Allowed)
        {
            return confirmation.Response!;
        }

        ct.ThrowIfCancellationRequested();

        for (var index = 0; index < scripts.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var output = await driver.ExecShellAsync(target.Id, scripts[index], "/bin/sh", ct);
            var failure = DescribeContainerFileWriteFailure(path, target.Name, output);
            if (failure is not null)
            {
                return Wrap(
                    "write_container_file",
                    false,
                    failure.Value.Message,
                    guidance: "Confirm the target is a writable file path (or pass createDirectories=true) and that the image provides /bin/sh, base64, chmod, chown and mv.",
                    failure: new { reason = failure.Value.Reason, container = target.Name, containerId = target.Id, path });
            }

            var isCommit = index == scripts.Count - 1;
            if (isCommit && !output.Contains(ContainerFileWriteOkMarker, StringComparison.Ordinal))
            {
                return Wrap(
                    "write_container_file",
                    false,
                    $"File write failed inside container '{target.Name}'. Runtime output: {SafeDisplayValue(output)}",
                    guidance: "Confirm the target directory exists (or pass createDirectories=true) and that the image provides /bin/sh, base64 and mv.",
                    failure: new { reason = "write_failed", container = target.Name, containerId = target.Id, path });
            }
        }

        var summary = JsonSerializer.Serialize(new
        {
            container = target.Name,
            containerId = target.Id,
            path,
            bytesWritten = contentBytes.Length,
            sha256,
            backupPath = backup ? path + ".bak" : null,
            createdDirectories = createDirectories,
        }, JsonOptions);

        return Wrap("write_container_file", true, summary);
    }

    [McpServerTool, Description("Get recent logs from a container.")]
    public static async Task<string> GetContainerLogs(
        [Description("Container ID or name")] string id,
        [Description("Number of recent log lines to return (default 500)")] int? tail = null,
        IWslcDriver driver = null!,
        CancellationToken ct = default)
    {
        RequireNonEmpty(id, "container id");
        return await driver.GetContainerLogsAsync(id, tail ?? 500, ct);
    }

    // ── Images ───────────────────────────────────────────────────────

    [McpServerTool, Description("List all downloaded container images.")]
    public static async Task<string> ListImages(IWslcDriver driver, CancellationToken ct)
        => await driver.GetImagesAsync(ct);

    [McpServerTool, Description("Pull (download) a container image from a registry.")]
    public static async Task<string> PullImage(
        [Description("Image name to pull, e.g. 'ubuntu:24.04' or 'nginx:alpine'")] string image,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(image, "image name");
        return await driver.PullImageAsync(image, ct);
    }

    [McpServerTool, Description("Build an image from a Dockerfile and a local Build Context. Returns the redacted structured result JSON. Stdin Build Context and Dockerfile inputs are rejected, Build Arguments values are never returned or logged, registry policy denials are classified as policy_blocked, and no extra human elicitation is required.")]
    public static async Task<string> BuildImage(
        [Description("Tag for the built image, e.g. 'app:latest'")] string tag,
        [Description("Fully qualified path to an existing local Build Context")] string contextPath,
        [Description("Optional Dockerfile path. Relative paths resolve against the Build Context; '-' is not allowed.")] string? dockerfile = null,
        [Description("Optional Build Arguments map from argument name to value. Values are protected and never returned or logged.")] Dictionary<string, string>? buildArgs = null,
        [Description("Optional build target for a multi-stage Dockerfile")] string? target = null,
        [Description("Optional map of image labels")] Dictionary<string, string>? labels = null,
        [Description("If true, do not use the build cache")] bool noCache = false,
        [Description("If true, always attempt to pull newer base images")] bool pull = false,
        ImageBuildService buildService = null!,
        CancellationToken ct = default)
    {
        try
        {
            var result = await buildService.BuildAsync(new ImageBuildRequest
            {
                Tag = tag,
                ContextPath = contextPath,
                Dockerfile = dockerfile,
                BuildArgs = buildArgs,
                Target = target,
                Labels = labels,
                NoCache = noCache,
                Pull = pull
            }, ct);

            return JsonSerializer.Serialize(result, JsonOptions);
        }
        catch (ImageBuildValidationException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool, Description("Remove (delete) a downloaded image by ID or tag. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation before execution.")]
    public static async Task<string> RemoveImage(
        [Description("Image ID or tag")] string id,
        IWslcDriver driver,
        McpServer server,
        CancellationToken ct)
    {
        RequireNonEmpty(id, "image id");
        var confirmation = await RequestHumanApprovalAsync(
            "remove_image",
            $"Remove image '{SafeDisplayValue(id)}'.",
            server,
            ct);
        if (!confirmation.Allowed)
        {
            return confirmation.Response!;
        }

        ct.ThrowIfCancellationRequested();
        var result = await driver.RemoveImageAsync(id, ct);
        return WithSessionWarningPrefixIfNeeded("remove_image", result);
    }

    [McpServerTool, Description("Inspect an image and return detailed metadata.")]
    public static async Task<string> InspectImage(
        [Description("Image ID or tag")] string id,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(id, "image id");
        return await driver.InspectImageAsync(id, ct);
    }

    [McpServerTool, Description("Start a chunked image tar upload. Returns JSON metadata containing the uploadId property.")]
    public static string StartImageUpload(ImageUploadStore store)
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        return JsonSerializer.Serialize(store.Start(), options);
    }

    [McpServerTool, Description("Append the next base64 chunk to an image tar upload. Chunks must be ordered and no larger than 3 KB decoded.")]
    public static Task<string> UploadImageChunk(
        [Description("The uploadId property from the JSON returned by start_image_upload")] string uploadId,
        [Description("Zero-based chunk sequence number")] int sequence,
        [Description("Base64 data for one tar chunk, maximum 3 KB decoded")] string base64Chunk,
        ImageUploadStore store,
        CancellationToken ct) =>
        store.AppendChunkAsync(uploadId, sequence, base64Chunk, ct);

    [McpServerTool, Description("Finish a chunked image tar upload and load it into WSLC.")]
    public static Task<string> FinishImageUpload(
        [Description("The uploadId property from the JSON returned by start_image_upload")] string uploadId,
        ImageUploadStore store,
        IWslcDriver driver,
        CancellationToken ct) =>
        store.CompleteAsync(uploadId, (path, token) => driver.LoadImageAsync(path, null, token), ct);

    [McpServerTool, Description("Load a local .tar container image archive into the WSLC image store.")]
    public static async Task<string> LoadImage(
        [Description("Existing local .tar path on the Wincontainer host; provide this or tarData, not both.")] string? tarPath = null,
        [Description("Base64-encoded .tar archive, maximum 512 MB decoded; provide this or tarPath, not both.")] string? tarData = null,
        IWslcDriver driver = null!,
        CancellationToken ct = default)
    {
        var hasPath = !string.IsNullOrWhiteSpace(tarPath);
        var hasData = !string.IsNullOrWhiteSpace(tarData);
        if (hasPath == hasData)
            return "Validation error: provide exactly one of tarPath or tarData.";

        var guidance = "Use tar save/load for portable deploy flow. Avoid bind mounts in the default session; prefer named volumes.";
        var result = await driver.LoadImageAsync(tarPath, tarData, ct);
        if (IsWslcError(result) && result.Contains("image", StringComparison.OrdinalIgnoreCase))
        {
            result += " Guidance: image metadata looks stale. Re-export the tar from source and load again.";
        }

        return Wrap("load_image", !IsWslcError(result), result, guidance: guidance);
    }

    [McpServerTool, Description("Redeploy only the web container. Keeps DB container, network, and app data unchanged. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation before execution.")]
    public static async Task<string> RedeployWebOnly(
        [Description("Web container id or name")] string webContainerId,
        [Description("Replacement image for web container")] string image,
        [Description("Optional container name")] string? name,
        [Description("Comma-separated port mappings, e.g. '80:80,8080:80/tcp'")] string? ports,
        [Description("Comma-separated volume mounts, e.g. '/host:/container,/data:/data'")] string? volumes,
        [Description("Comma-separated environment variables, e.g. 'KEY1=val1,KEY2=val2'")] string? env,
        [Description("Optional network name to attach the container to, e.g. 'famnet'")] string? network,
        IWslcDriver driver,
        McpServer server,
        CancellationToken ct)
    {
        var portConversion = PortBindingConverter.ConvertLocalOnly(
            ports?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (!portConversion.Success)
            return Wrap("redeploy_web_only", false, $"Validation error: {portConversion.Error}");

        var confirmation = await RequestHumanApprovalAsync(
            "redeploy_web_only",
            BuildRedeployDisplaySummary(webContainerId, image, name, ports, volumes, env, network),
            server,
            ct);
        if (!confirmation.Allowed)
        {
            return confirmation.Response!;
        }

        ct.ThrowIfCancellationRequested();
        var stop = await driver.StopContainerAsync(webContainerId, ct);
        if (IsWslcError(stop))
            return Wrap("redeploy_web_only", false, stop);

        ct.ThrowIfCancellationRequested();
        var remove = await driver.RemoveContainerAsync(webContainerId, ct: ct);
        if (IsWslcError(remove))
            return Wrap("redeploy_web_only", false, remove);

        ct.ThrowIfCancellationRequested();
        var run = await driver.RunContainerAsync(
            image,
            name,
            portConversion.Bindings,
            volumes?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            env?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            ct,
            network);

        return WithSessionWarningPrefixIfNeeded("redeploy_web_only", run);
    }

    // ── Volumes ──────────────────────────────────────────────────────

    [McpServerTool, Description("List all storage volumes.")]
    public static async Task<string> ListVolumes(IWslcDriver driver, CancellationToken ct)
        => await driver.GetVolumesAsync(ct);

    [McpServerTool, Description("Create a new storage volume.")]
    public static async Task<string> CreateVolume(
        [Description("Volume name")] string name,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(name, "volume name");
        return await driver.CreateVolumeAsync(name, ct);
    }

    [McpServerTool, Description("Remove (delete) a storage volume by name. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation before execution.")]
    public static async Task<string> RemoveVolume(
        [Description("Volume name")] string name,
        IWslcDriver driver,
        McpServer server,
        CancellationToken ct,
        [Description("Set true to confirm destructive action for DB-related resources.")] bool confirmDestructive = false)
    {
        RequireNonEmpty(name, "volume name");
        if (name.Contains("db", StringComparison.OrdinalIgnoreCase) && !confirmDestructive)
        {
            return Wrap(
                "remove_volume",
                false,
                "Blocked destructive action on DB-related resource.",
                guidance: "Re-run with confirmDestructive=true after you confirm this is intended.");
        }

        var confirmation = await RequestHumanApprovalAsync(
            "remove_volume",
            $"Remove volume '{SafeDisplayValue(name)}'.",
            server,
            ct);
        if (!confirmation.Allowed)
        {
            return confirmation.Response!;
        }

        ct.ThrowIfCancellationRequested();
        var result = await driver.RemoveVolumeAsync(name, ct);
        return WithSessionWarningPrefixIfNeeded("remove_volume", result);
    }

    [McpServerTool, Description("Inspect a volume and return detailed information.")]
    public static async Task<string> InspectVolume(
        [Description("Volume name")] string name,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(name, "volume name");
        return await driver.InspectVolumeAsync(name, ct);
    }

    // ── Networks ─────────────────────────────────────────────────────

    [McpServerTool, Description("List all container networks.")]
    public static async Task<string> ListNetworks(IWslcDriver driver, CancellationToken ct)
        => await driver.GetNetworksAsync(ct);

    [McpServerTool, Description("Create a new container network.")]
    public static async Task<string> CreateNetwork(
        [Description("Network name")] string name,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(name, "network name");
        return await driver.CreateNetworkAsync(name, ct);
    }

    [McpServerTool, Description("Remove (delete) a container network by name. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation before execution.")]
    public static async Task<string> RemoveNetwork(
        [Description("Network name")] string name,
        IWslcDriver driver,
        McpServer server,
        CancellationToken ct)
    {
        RequireNonEmpty(name, "network name");
        var confirmation = await RequestHumanApprovalAsync(
            "remove_network",
            $"Remove network '{SafeDisplayValue(name)}'.",
            server,
            ct);
        if (!confirmation.Allowed)
        {
            return confirmation.Response!;
        }

        ct.ThrowIfCancellationRequested();
        var result = await driver.RemoveNetworkAsync(name, ct);
        return WithSessionWarningPrefixIfNeeded("remove_network", result);
    }

    [McpServerTool, Description("Inspect a network and return detailed information.")]
    public static async Task<string> InspectNetwork(
        [Description("Network name")] string name,
        IWslcDriver driver,
        CancellationToken ct)
    {
        RequireNonEmpty(name, "network name");
        return await driver.InspectNetworkAsync(name, ct);
    }

    // ── Template Discovery ───────────────────────────────────────────

    [McpServerTool, Description("Search the first-party Template Catalog. Read-only: reports stable IDs, categories, verification, and installability from the shared catalog without calling the container runtime and without returning Compose, environment maps, or secret values.")]
    public static async Task<string> SearchTemplates(
        ITemplateCatalog catalog,
        CancellationToken ct,
        [Description("Optional free-text query matched case-insensitively against template name, description, and category. Omit or leave empty to list every template.")] string? query = null,
        [Description("Optional category filter matched case-insensitively, for example \"Databases\".")] string? category = null)
    {
        var snapshot = await catalog.GetCatalogAsync(ct);
        var metadata = await catalog.GetMetadataAsync(ct);
        var view = TemplateDiscovery.Search(snapshot, metadata, query, category);
        return Wrap("search_templates", true, TemplateDiscovery.Serialize(view));
    }

    [McpServerTool, Description("Get one Template from the first-party catalog by its stable ID. Read-only: returns the normalized public entry without calling the container runtime and without returning Compose, environment maps, or secret values. Includes the entry's setup notes, documentation URLs and a safe access summary (URLs and published ports). For an Installable Template it also returns the declared Install Parameter metadata, the requested network, required secret names, and the Readiness Check kind.")]
    public static async Task<string> GetTemplate(
        ITemplateCatalog catalog,
        [Description("Stable template ID returned by search_templates, for example \"home-assistant\".")] string templateId,
        CancellationToken ct)
    {
        RequireNonEmpty(templateId, "template id");

        var snapshot = await catalog.GetCatalogAsync(ct);
        var metadata = await catalog.GetMetadataAsync(ct);
        var view = TemplateDiscovery.Find(snapshot, metadata, templateId);
        if (view is null)
        {
            return Wrap(
                "get_template",
                false,
                guidance: "Use search_templates to list the stable IDs in the current catalog.",
                failure: new { reason = "template_not_found", templateId });
        }

        return Wrap("get_template", true, TemplateDiscovery.Serialize(view));
    }

    [McpServerTool, Description("Produce an immutable, single-use Install Preview for an Installable Template without changing the runtime. Resolves declared Install Parameter values, reports the exact image, ports, volumes, requested network, required secret names and Readiness Check, and fails closed on every container-name, host-port, named-volume or network conflict — conflicts are reported, never resolved, and an existing network is a conflict because installation never creates one. The preview expires after ten minutes and is invalidated if the catalog revision changes. Secret values are never accepted, echoed or stored; pass them only when the installation is approved.")]
    public static async Task<string> PreviewTemplateInstall(
        ITemplateCatalog catalog,
        ITemplateInstallPreviewStore previewStore,
        ITemplateInstallConflictProbe conflictProbe,
        [Description("Stable template ID returned by search_templates, for example \"postgres\".")] string templateId,
        CancellationToken ct,
        [Description("Optional object mapping declared Install Parameter names to values, for example {\"port\": \"5433\"}. Only declared non-secret parameters are accepted; unknown names, wrong types and out-of-range values are rejected.")] Dictionary<string, JsonElement>? parameters = null)
    {
        RequireNonEmpty(templateId, "template id");

        var snapshot = await catalog.GetCatalogAsync(ct);
        var entry = snapshot.Entries.FirstOrDefault(candidate =>
            string.Equals(TemplateIds.For(candidate), templateId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            return Wrap(
                "preview_template_install",
                false,
                guidance: "Use search_templates to list the stable IDs in the current catalog.",
                failure: new { reason = "template_not_found", templateId });
        }

        var evaluation = TemplateInstallValidator.Evaluate(snapshot, entry);
        if (evaluation.Plan is not { } plan)
        {
            return Wrap(
                "preview_template_install",
                false,
                guidance: "This template has no validated install definition, so it cannot be installed. Use get_template for its declared metadata.",
                failure: new
                {
                    reason = "not_installable",
                    templateId = TemplateIds.For(entry),
                    status = evaluation.Status,
                    installReason = evaluation.Reason,
                    field = evaluation.Field,
                });
        }

        var resolution = TemplateInstallParameterResolver.Resolve(plan, parameters);
        if (!resolution.IsSuccess)
        {
            return Wrap(
                "preview_template_install",
                false,
                guidance: "Retry with only the declared Install Parameter names and values inside their declared bounds. An ambiguous_binding failure means a volume_name value cannot be bound to exactly one declared volume; supply a name that matches one declared volume, or omit it so the template default applies.",
                failure: new { reason = "invalid_parameters", templateId = plan.TemplateId, parameters = resolution.Failures });
        }

        var probe = await conflictProbe.ProbeAsync(plan, resolution.Values, ct);
        if (!probe.RuntimeAvailable)
        {
            return Wrap(
                "preview_template_install",
                false,
                guidance: "The preview fails closed when the runtime cannot be inspected. Confirm the runtime is reachable with health_check, then retry. Nothing was installed or changed.",
                failure: new { reason = "runtime_unavailable", templateId = plan.TemplateId, message = probe.Reason });
        }

        if (probe.Conflicts.Count > 0)
        {
            return Wrap(
                "preview_template_install",
                false,
                guidance: "Choose different Install Parameter values that do not collide with existing runtime resources, then preview again. Nothing was installed or changed.",
                failure: new { reason = "install_conflict", templateId = plan.TemplateId, conflicts = probe.Conflicts });
        }

        var draft = TemplateInstallPreviewFactory.Create(
            plan,
            resolution.Values,
            new TemplateInstallPreviewCatalog(snapshot.CatalogId, snapshot.Revision),
            []);

        var preview = previewStore.Create(draft);
        return Wrap("preview_template_install", true, JsonSerializer.Serialize(preview, JsonOptions));
    }

    [McpServerTool, Description("Install an Installable Template from a valid, unconsumed Install Preview. DESTRUCTIVE: requires an in-request human Allow/Deny elicitation, and any required secret must be supplied by the human in that same form. Pulls and runs the exact digest-pinned image from the preview, persists the run configuration through protected local storage, and records non-secret Template Provenance. Every refusal (denied, cancelled, unsupported, missing secret, expired or drifted preview, runtime conflict) creates nothing and consumes the preview so it cannot be replayed. After the container starts, the declared Readiness Check (stable-running, tcp or http) is probed within a bounded timeout, retrying until the deadline, and reported as passed, failed or unavailable with a reason. A later failure never rolls back: created resources stay in place and are listed in createdResources together with the final inspect state, recent logs, the last completed step and safe guidance. success is true only when creation completed, the container was observed stably running, and the Readiness Check did not fail.")]
    public static async Task<string> InstallTemplate(
        TemplateInstallationService installService,
        McpServer server,
        [Description("Install Preview ID returned by preview_template_install. A preview is single-use and expires after ten minutes.")] string previewId,
        CancellationToken ct)
    {
        RequireNonEmpty(previewId, "preview id");

        var outcome = await installService.InstallAsync(
            previewId,
            (request, token) => RequestTemplateInstallApprovalAsync(server, request, token),
            ct);

        if (outcome is { Success: false, Failure: { } failure })
        {
            return Wrap(
                "install_template",
                false,
                guidance: InstallFailureGuidance(failure.Reason),
                failure: new
                {
                    reason = failure.Reason,
                    message = failure.Message,
                    detail = failure.Detail,
                    previewId = outcome.PreviewId,
                    templateId = outcome.TemplateId,
                    containerName = outcome.ContainerName,
                    conflicts = failure.Conflicts,
                    missingSecrets = failure.MissingSecrets,
                    parameterFailures = failure.ParameterFailures,
                    lastCompletedStep = outcome.LastCompletedStep,
                    createdResources = outcome.CreatedResources,
                    state = ParseJsonOrString(outcome.ContainerState),
                    logs = outcome.Logs,
                    readiness = outcome.Readiness is { } failedReadiness
                        ? new
                        {
                            kind = failedReadiness.Kind,
                            port = failedReadiness.Port,
                            hostPort = failedReadiness.HostPort,
                            path = failedReadiness.Path,
                            expectedStatus = failedReadiness.ExpectedStatus,
                            observedStatus = failedReadiness.ObservedStatus,
                            outcome = failedReadiness.Outcome,
                            ready = failedReadiness.Ready,
                            reason = failedReadiness.Reason,
                            detail = failedReadiness.Detail,
                            containerStableRunning = failedReadiness.ContainerStableRunning,
                            executed = true,
                        }
                        : null,
                    warnings = outcome.Warnings,
                });
        }

        var payload = new
        {
            containerName = outcome.ContainerName,
            templateId = outcome.TemplateId,
            image = outcome.Image,
            imageDigest = outcome.ImageDigest,
            state = ParseJsonOrString(outcome.ContainerState),
            logs = outcome.Logs,
            readiness = outcome.Readiness is { } readiness
                ? new
                {
                    kind = readiness.Kind,
                    port = readiness.Port,
                    hostPort = readiness.HostPort,
                    path = readiness.Path,
                    expectedStatus = readiness.ExpectedStatus,
                    observedStatus = readiness.ObservedStatus,
                    outcome = readiness.Outcome,
                    ready = readiness.Ready,
                    reason = readiness.Reason,
                    detail = readiness.Detail,
                    containerStableRunning = readiness.ContainerStableRunning,
                    executed = true,
                }
                : null,
            lastCompletedStep = outcome.LastCompletedStep,
            provenance = outcome.Provenance,
            provenanceRecorded = outcome.ProvenanceRecorded,
            warnings = outcome.Warnings,
        };

        return Wrap(
            "install_template",
            true,
            JsonSerializer.Serialize(payload, JsonOptions),
            guidance: InstallReadinessGuidance(outcome));
    }

    private static string? InstallReadinessGuidance(TemplateInstallResult outcome)
    {
        var readiness = outcome.Readiness?.Outcome switch
        {
            TemplateReadinessOutcomes.Failed =>
                "The container is installed but its Readiness Check failed. Inspect the returned container state and recent logs, fix the cause, then retry or remove the container; a started container is never rolled back.",
            TemplateReadinessOutcomes.Unavailable =>
                "The container is installed but its Readiness Check could not obtain evidence, so it is not known to be ready. Confirm the declared port mapping and that the runtime is reachable, then run the check again.",
            _ => null,
        };

        if (readiness is not null)
        {
            return readiness;
        }

        return outcome.ProvenanceRecorded
            ? null
            : "The container is installed, but Template Provenance could not be recorded. Use get_template_provenance to confirm.";
    }

    [McpServerTool, Description("Read Template Provenance: which template, catalog revision, schema version, image digest and Install Preview produced a container, and whether that installation succeeded. Read-only and non-secret: it never returns secret values. Omit containerName to list every recorded installation.")]
    public static string GetTemplateProvenance(
        ITemplateInstallProvenanceStore provenanceStore,
        [Description("Optional container name. When omitted, every recorded installation is listed.")] string? containerName = null)
    {
        if (string.IsNullOrWhiteSpace(containerName))
        {
            return Wrap(
                "get_template_provenance",
                true,
                JsonSerializer.Serialize(new { records = provenanceStore.List() }, JsonOptions));
        }

        var record = provenanceStore.Find(containerName);
        if (record is null)
        {
            return Wrap(
                "get_template_provenance",
                false,
                guidance: "Pass the container name returned by install_template, or omit it to list every recorded installation.",
                failure: new { reason = "provenance_not_found", containerName });
        }

        return Wrap("get_template_provenance", true, JsonSerializer.Serialize(record, JsonOptions));
    }

    private static string? InstallFailureGuidance(string reason) => reason switch
    {
        "invalid_preview" or "preview_expired" =>
            "Create a new Install Preview with preview_template_install and approve that one. Nothing was installed.",
        "catalog_revision_changed" or "repreview_required" =>
            "The catalog or resolved plan changed. Create a new Install Preview and approve that one. Nothing was installed.",
        "install_conflict" =>
            "Choose different names, host ports or named volumes and create a new Install Preview. Nothing was installed.",
        "runtime_unavailable" =>
            "Confirm the runtime is reachable with health_check, then create a new Install Preview. Nothing was installed.",
        "human_approval_denied" =>
            "Re-run and choose Allow only if you intend to install this template. Nothing was installed.",
        "missing_secret" =>
            "Re-run and supply every required secret in the approval form. A secret is never generated or reused. Nothing was installed.",
        "elicitation_unsupported" or "elicitation_unavailable" =>
            "Run this from an MCP client that supports in-request elicitation. Nothing was installed.",
        "image_not_pinned" =>
            "The Install Preview did not pin an image digest. Create a new Install Preview from a catalog that pins digests. Nothing was installed.",
        "image_pull_failed" =>
            "Confirm the digest-pinned image is reachable from the runtime, then create a new Install Preview. Nothing was installed.",
        "catalog_unavailable" =>
            "The Template Catalog could not be read, so the preview cannot be resolved. Confirm the catalog is reachable by calling search_templates, then create a new Install Preview. Nothing was installed.",
        "volume_create_failed" or "run_failed" or "invalid_ports" =>
            "Check the runtime errors. Anything this attempt already created is kept in place and listed in createdResources; remove it manually before retrying with a new Install Preview.",
        "config_persist_failed" =>
            "Protected container configuration could not be written. The container and volumes that were created are kept in place and listed in createdResources. Check protected-storage availability, then remove what was created or retry with a new Install Preview.",
        "readiness_failed" =>
            "The container was created but did not become ready as the template declared. It is kept in place: use the returned inspect state, recent logs, readiness outcome and createdResources to diagnose it, then retry or remove what was created. Nothing is deleted automatically.",
        _ => "Inspect the failure reason and createdResources before retrying.",
    };

    private static object? ParseJsonOrString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.Clone();
        }
        catch
        {
            return value;
        }
    }

    /// <summary>
    /// The only approval prompt that also collects secrets. It always elicits, even when the
    /// destructive-confirmation kill switch is off, because a secret can only come from the human.
    /// A secret value is read from the response and handed straight to the installation; it is
    /// never placed in the prompt, a log, a response or provenance.
    /// </summary>
    private static async Task<TemplateInstallApproval> RequestTemplateInstallApprovalAsync(
        McpServer? server,
        TemplateInstallApprovalRequest request,
        CancellationToken ct)
    {
        if (server?.ClientCapabilities?.Elicitation?.Form is null)
        {
            return TemplateInstallApproval.Deny(
                "elicitation_unsupported",
                "Installation is blocked because the MCP client does not support elicitation. Nothing was installed.");
        }

        try
        {
            var schema = new ElicitRequestParams.RequestSchema
            {
                Properties =
                {
                    ["Allow"] = new ElicitRequestParams.UntitledSingleSelectEnumSchema
                    {
                        Enum = ["allow", "deny"]
                    }
                },
                Required = ["Allow"]
            };

            foreach (var secret in request.Secrets)
            {
                schema.Properties[secret.Name] = new ElicitRequestParams.StringSchema
                {
                    Title = secret.Label,
                    Description = $"Required secret '{secret.Name}'. It is passed to the container as an environment variable and stored only in protected local configuration.",
                    MinLength = 1,
                };
                schema.Required.Add(secret.Name);
            }

            var message = BuildInstallApprovalMessage(request);
            var result = await server.ElicitAsync(
                new ElicitRequestParams
                {
                    Message = message,
                    RequestedSchema = schema,
                },
                ct);
            ct.ThrowIfCancellationRequested();

            if (!string.Equals(result.Action, "accept", StringComparison.Ordinal)
                || result.Content is null
                || !result.Content.TryGetValue("Allow", out var allowValue)
                || allowValue.ValueKind != JsonValueKind.String
                || !string.Equals(allowValue.GetString(), "allow", StringComparison.Ordinal))
            {
                return TemplateInstallApproval.Deny(
                    "human_approval_denied",
                    "The installation was not approved. Nothing was installed.");
            }

            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            var missing = new List<string>();
            foreach (var secret in request.Secrets)
            {
                if (!result.Content.TryGetValue(secret.Name, out var value)
                    || value.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(value.GetString()))
                {
                    missing.Add(secret.Name);
                    continue;
                }

                secrets[secret.Name] = value.GetString()!;
            }

            if (missing.Count > 0)
            {
                return TemplateInstallApproval.Deny(
                    "missing_secret",
                    $"A required secret was not supplied: {string.Join(", ", missing)}. Nothing was installed.");
            }

            return TemplateInstallApproval.Allow(secrets);
        }
        catch (InvalidOperationException) when (!ct.IsCancellationRequested)
        {
            return TemplateInstallApproval.Deny(
                "elicitation_unavailable",
                "Installation is blocked because human elicitation failed. Nothing was installed.");
        }
        catch (McpException) when (!ct.IsCancellationRequested)
        {
            return TemplateInstallApproval.Deny(
                "elicitation_unavailable",
                "Installation is blocked because human elicitation failed. Nothing was installed.");
        }
    }

    private static string BuildInstallApprovalMessage(TemplateInstallApprovalRequest request)
    {
        var session = BuildSessionContext();
        var ports = request.Ports.Count == 0
            ? "none"
            : string.Join(", ", request.Ports.Select(port =>
                port.HostPort is { } hostPort ? $"{hostPort}:{port.Container}/{port.Protocol}" : $"{port.Container}/{port.Protocol}"));
        var volumes = request.Volumes.Count == 0
            ? "none"
            : string.Join(", ", request.Volumes.Select(volume => $"{volume.Name}:{volume.ContainerPath}"));
        var parameters = request.Parameters.Count == 0
            ? "none"
            : string.Join(", ", request.Parameters.Select(parameter => $"{parameter.Name}={SafeDisplayValue(parameter.Value)}"));
        var warnings = request.Warnings.Count == 0
            ? "none"
            : string.Join("; ", request.Warnings.Select(warning => $"{warning.Code}: {warning.Message}"));
        var secrets = request.Secrets.Count == 0
            ? "none"
            : string.Join(", ", request.Secrets.Select(secret => $"{secret.Name} ({secret.Label})"));

        var message =
            $"Install template '{SafeDisplayValue(request.TemplateId)}' as container " +
            $"'{SafeDisplayValue(request.ContainerName)}' from catalog revision " +
            $"'{SafeDisplayValue(request.CatalogRevision)}'.\n" +
            $"Image (exact digest): {SafeDisplayValue(request.Image)}\n" +
            $"Ports: {ports}\n" +
            $"Volumes: {volumes}\n" +
            $"Parameters: {parameters}\n" +
            $"Readiness Check after start: {request.Readiness.Kind}" +
            (request.Readiness.Port is { } readinessPort ? $":{readinessPort}" : string.Empty) + "\n" +
            $"Warnings: {warnings}\n" +
            $"Secrets required (never echoed): {secrets}\n\n" +
            $"Session: {session.SessionName} ({(session.VisibleInUi ? "visible" : "hidden")}, " +
            $"{(session.AdminSession ? "administrator" : "non-administrator")})\n" +
            $"Session ID: {session.SessionId}";

        if (!string.IsNullOrWhiteSpace(session.Warning))
        {
            message += $"\n\n{session.Warning}";
        }

        return message;
    }

    // ── System ───────────────────────────────────────────────────────

    [McpServerTool, Description("Check whether the wslc runtime is available and healthy.")]
    public static async Task<string> HealthCheck(IWslcDriver driver, CancellationToken ct)
    {
        var available = await driver.IsAvailableAsync(ct);
        var version = await driver.GetVersionAsync(ct);
        return System.Text.Json.JsonSerializer.Serialize(new { ok = available, wslcVersion = version });
    }

    [McpServerTool, Description("Get the wslc runtime version string.")]
    public static async Task<string> GetVersion(IWslcDriver driver, CancellationToken ct)
        => await driver.GetVersionAsync(ct);
}
