namespace WinContainers.Service.Mcp;

internal static class WincontainerSkillCatalog
{
    public const string UriPrefix = "skill://wincontainer/";
    public const string DeploymentSkillUri =
        UriPrefix + "deploying-to-wincontainer/SKILL.md";

    public static string ServerInstructions =>
        $"For deployment, image import or upload, redeploy, invisible-container diagnosis, " +
        $"session-visibility troubleshooting, or volume-limit requests, load the Wincontainer " +
        $"operational skill at {DeploymentSkillUri} before planning or changing Wincontainer " +
        "state. Load it from this connected MCP server through the host's Skills workflow so " +
        "the host applies manifest verification and any required approval. Simple list, inspect, " +
        "and health-check requests do not require the skill.";

    private const int MaxResourceCount = 512;
    private const long MaxTotalSizeBytes = 16L * 1024 * 1024;

    public static string ValidateAndResolve(string baseDirectory)
    {
        var skillsDirectory = Path.Combine(baseDirectory, "Skills");
        if (!Directory.Exists(skillsDirectory))
        {
            throw new DirectoryNotFoundException(
                $"The packaged MCP skill catalog was not found at '{skillsDirectory}'.");
        }

        var directoryOptions = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = false
        };
        var skillDirectories = Directory
            .EnumerateDirectories(skillsDirectory, "*", directoryOptions)
            .Where(path => !Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal))
            .ToArray();
        if (skillDirectories.Length == 0)
        {
            throw new InvalidOperationException(
                $"The packaged MCP skill catalog at '{skillsDirectory}' is empty.");
        }

        foreach (var skillDirectory in skillDirectories)
        {
            var skillName = Path.GetFileName(skillDirectory);
            var skillFile = Path.Combine(skillDirectory, "SKILL.md");
            if (!File.Exists(skillFile))
            {
                throw new InvalidDataException(
                    $"MCP skill directory '{skillName}' is missing its SKILL.md entry point.");
            }

            ValidatePackageLimits(skillName, skillDirectory);
        }

        return skillsDirectory;
    }

    private static void ValidatePackageLimits(string skillName, string skillDirectory)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = false,
            RecurseSubdirectories = true
        };

        var resourceFiles = Directory
            .EnumerateFiles(skillDirectory, "*", options)
            .Where(path => !HasDotPrefixedSegment(skillDirectory, path))
            .ToArray();

        if (resourceFiles.Length > MaxResourceCount)
        {
            throw new InvalidDataException(
                $"MCP skill '{skillName}' has {resourceFiles.Length} resources; the maximum is {MaxResourceCount}.");
        }

        long totalSize = 0;
        foreach (var resourceFile in resourceFiles)
        {
            totalSize = checked(totalSize + new FileInfo(resourceFile).Length);
            if (totalSize > MaxTotalSizeBytes)
            {
                throw new InvalidDataException(
                    $"MCP skill '{skillName}' exceeds the {MaxTotalSizeBytes} byte package limit.");
            }
        }
    }

    private static bool HasDotPrefixedSegment(string rootDirectory, string path)
    {
        var relativePath = Path.GetRelativePath(rootDirectory, path);
        return relativePath
            .Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.StartsWith(".", StringComparison.Ordinal));
    }
}
