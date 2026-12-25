using System.Text.Json;
using WinContainers.Core;

namespace WinContainers.Runtime;

/// <summary>
/// Parses typed image identity evidence from <c>wslc image inspect</c> output. The parser
/// never throws and never leaks command output into plans; failures become error evidence.
/// </summary>
public static class WslcImageIdentityParser
{
    public static ImageIdentityEvidence Parse(string reference, string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
            return new ImageIdentityEvidence(reference, Error: "Image identity could not be resolved.");

        var trimmed = rawOutput.Trim();
        if (trimmed.StartsWith("wslc error (", StringComparison.Ordinal)
            || trimmed.StartsWith("Validation error:", StringComparison.Ordinal)
            || trimmed.StartsWith("Error:", StringComparison.Ordinal)
            || trimmed.StartsWith("Error response", StringComparison.Ordinal))
        {
            return new ImageIdentityEvidence(reference, Error: trimmed);
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                if (root.GetArrayLength() == 0)
                    return new ImageIdentityEvidence(reference, Error: "Image identity could not be resolved.");
                root = root[0];
            }

            if (root.ValueKind != JsonValueKind.Object)
                return new ImageIdentityEvidence(reference, Error: "Image identity could not be resolved.");

            var imageId = FindString(root, "Id", "ID", "ImageId", "ImageID");
            var digest = FindString(root, "Digest");
            if (string.IsNullOrWhiteSpace(digest))
                digest = FindRepoDigest(root);

            if (string.IsNullOrWhiteSpace(imageId) && string.IsNullOrWhiteSpace(digest))
                return new ImageIdentityEvidence(reference, Error: "Image identity could not be resolved.");

            return new ImageIdentityEvidence(reference, imageId, digest);
        }
        catch (JsonException)
        {
            return new ImageIdentityEvidence(reference, Error: "Image identity could not be resolved.");
        }
    }

    private static string? FindString(JsonElement element, params string[] names)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }

        return null;
    }

    private static string? FindRepoDigest(JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, "RepoDigests", StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in property.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;
                var value = item.GetString();
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                var at = value.IndexOf('@');
                return at >= 0 && at + 1 < value.Length ? value[(at + 1)..] : value;
            }
        }

        return null;
    }
}
