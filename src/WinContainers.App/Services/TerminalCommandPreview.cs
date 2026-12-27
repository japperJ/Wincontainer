using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// Builds the <c>wslc</c> preview for Terminal commands without letting placeholder values
/// that have not yet been replaced fail command-builder validation.
/// </summary>
public static class TerminalCommandPreview
{
    public static string? BuildWslc(
        Func<IReadOnlyDictionary<string, string>, IReadOnlyList<string>?> buildArguments,
        IReadOnlyDictionary<string, string> parameters)
    {
        ArgumentNullException.ThrowIfNull(buildArguments);
        ArgumentNullException.ThrowIfNull(parameters);

        try
        {
            var args = buildArguments(parameters);
            return args is null ? null : $"wslc {WslcCommands.FormatCommandLine(args)}";
        }
        catch (ArgumentException)
        {
            // Placeholder parameters such as <id> are intentionally invalid runtime values;
            // hide the preview until the required inputs are filled in.
            return null;
        }
    }
}
