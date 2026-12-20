namespace WinContainers_App.Services;

/// <summary>
/// Single mapping from the level-filter labels shown in the UI to the minimum <see cref="LogLevel"/>
/// they keep. Shared by the Output pane and the detached Log Window so the two never diverge.
/// </summary>
public static class LogLevelFilters
{
    /// <summary>Filter labels offered by the Output pane and every Log Window.</summary>
    public static IReadOnlyList<string> Labels { get; } = new[] { "All", "Info", "Warnings", "Errors" };

    public static LogLevel MinimumLevel(string? filter) => filter switch
    {
        "All" => LogLevel.Debug,
        "Info" => LogLevel.Info,
        "Warnings" => LogLevel.Warning,
        "Errors" => LogLevel.Error,
        _ => LogLevel.Info,
    };
}
