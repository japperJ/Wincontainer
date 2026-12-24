namespace WinContainers.Core;

/// <summary>
/// Typed options for a single container run. Compose orchestration passes this shape to
/// <c>IWslcDriver</c> instead of raw command-line arguments so command construction stays typed.
/// </summary>
public sealed record ContainerRunSpec
{
    public required string Image { get; init; }
    public string? Name { get; init; }
    public IReadOnlyList<string> Ports { get; init; } = [];
    public IReadOnlyList<string> Volumes { get; init; } = [];
    public IReadOnlyList<string> Environment { get; init; } = [];
    public string? Network { get; init; }
    public string? Entrypoint { get; init; }
    public string? Command { get; init; }
    public IReadOnlyDictionary<string, string> Labels { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}
