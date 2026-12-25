namespace WinContainers.Runtime.Compose;

/// <summary>
/// Options for parsing a Compose file graph. File lists are ordered from lowest to highest
/// precedence, matching <c>docker compose -f base.yml -f override.yml</c>.
/// </summary>
public sealed record ComposeParseOptions
{
    public string? DefaultProjectName { get; init; }

    /// <summary>
    /// When set, a Compose file's explicit <c>name</c> must match this identity. Used when a
    /// route or caller addresses an existing project by name.
    /// </summary>
    public string? ExpectedProjectName { get; init; }

    public string? SourcePath { get; init; }
    public string? ProjectDirectory { get; init; }

    /// <summary>Full ordered file graph (first entry is the base file).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Additional override files merged after the base file.</summary>
    public IReadOnlyList<string> MergeFiles { get; init; } = [];

    /// <summary>
    /// Explicit interpolation environment. When null, the process environment is used as the
    /// shell layer. In both cases values from the project <c>.env</c> file are used as defaults.
    /// </summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    public IReadOnlyList<string> Profiles { get; init; } = [];

    public bool IncludeSiblingOverride { get; init; } = true;
}
