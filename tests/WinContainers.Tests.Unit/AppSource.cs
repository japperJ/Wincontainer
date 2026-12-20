namespace WinContainers.Tests.Unit;

/// <summary>
/// Reads a source file from the WinUI App project, which the unit tests cannot reference
/// directly. Paths are relative to the App project root.
/// </summary>
internal static class AppSource
{
    public static string Read(string pathRelativeToAppProject) =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App",
            pathRelativeToAppProject)));
}
