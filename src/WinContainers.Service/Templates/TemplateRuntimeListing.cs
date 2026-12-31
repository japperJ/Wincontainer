using System.Text.Json;

namespace WinContainers.Service.Templates;

/// <summary>
/// One strict reading of a runtime listing, shared by every probe that has to decide whether the
/// driver returned real resource output or error text. JSON and successful empty output are known
/// listings; malformed output and error text are unknown.
/// </summary>
internal static class TemplateRuntimeListing
{
    public static bool IsParseable(string? output)
    {
        if (output is null)
            return false;

        var trimmed = output.Trim();
        if (trimmed.Length == 0)
            return true;

        if (trimmed[0] == '[')
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                return document.RootElement.ValueKind == JsonValueKind.Array;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        if (trimmed[0] != '{')
            return false;

        // Table-ish drivers emit one JSON object per line; every non-empty line must parse.
        var sawObject = false;
        foreach (var line in trimmed.Split('\n'))
        {
            var candidate = line.Trim();
            if (candidate.Length == 0)
                continue;

            try
            {
                using var document = JsonDocument.Parse(candidate);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return false;
            }
            catch (JsonException)
            {
                return false;
            }

            sawObject = true;
        }

        return sawObject;
    }
}
