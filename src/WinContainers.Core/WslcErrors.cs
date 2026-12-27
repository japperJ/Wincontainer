namespace WinContainers.Core;

/// <summary>
/// Recognizes failure results returned by the WSLC driver and command builders so every
/// REST, MCP, AI, and UI caller classifies runtime and validation failures the same way.
/// </summary>
public static class WslcErrors
{
    public const string WslcErrorPrefix = "wslc error (";
    public const string ValidationErrorPrefix = "Validation error:";

    public static bool IsError(string? output)
    {
        if (output is null)
            return false;

        var value = output.TrimStart();
        return value.StartsWith(WslcErrorPrefix, StringComparison.OrdinalIgnoreCase)
            || value.StartsWith(ValidationErrorPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
