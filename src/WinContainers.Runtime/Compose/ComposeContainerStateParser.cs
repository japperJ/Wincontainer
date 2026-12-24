using System.Text.Json;

namespace WinContainers.Runtime.Compose;

internal sealed record ComposeContainerRuntimeState(
    string Status,
    string? HealthStatus,
    int? ExitCode)
{
    public bool IsRunning => string.Equals(Status, "running", StringComparison.OrdinalIgnoreCase);
    public bool IsHealthy => string.Equals(HealthStatus, "healthy", StringComparison.OrdinalIgnoreCase);
    public bool IsExited => string.Equals(Status, "exited", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Status, "completed", StringComparison.OrdinalIgnoreCase);
    public bool CompletedSuccessfully => IsExited && ExitCode == 0;
}

internal static class ComposeContainerStateParser
{
    public static ComposeContainerRuntimeState Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new ComposeContainerRuntimeState(string.Empty, null, null);

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                root = root[0];
            if (root.ValueKind != JsonValueKind.Object)
                return new ComposeContainerRuntimeState(string.Empty, null, null);

            var state = root.TryGetProperty("State", out var stateElement)
                && stateElement.ValueKind == JsonValueKind.Object
                ? stateElement
                : root;
            var status = ReadString(state, "Status")
                ?? ReadString(root, "Status")
                ?? string.Empty;
            var health = ReadString(state, "HealthStatus");
            if (state.TryGetProperty("Health", out var healthElement)
                && healthElement.ValueKind == JsonValueKind.Object)
            {
                health ??= ReadString(healthElement, "Status");
            }

            int? exitCode = null;
            if (state.TryGetProperty("ExitCode", out var exitElement)
                && exitElement.ValueKind == JsonValueKind.Number
                && exitElement.TryGetInt32(out var parsedExitCode))
            {
                exitCode = parsedExitCode;
            }

            return new ComposeContainerRuntimeState(status, health, exitCode);
        }
        catch (JsonException)
        {
            return new ComposeContainerRuntimeState(string.Empty, null, null);
        }
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
