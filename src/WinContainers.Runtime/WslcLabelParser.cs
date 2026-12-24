using System.Text.Json;

namespace WinContainers.Runtime;

/// <summary>
/// Parses the label representations emitted by wslc across containers, networks, and volumes.
/// Real <c>--format json</c> output carries labels as a comma-separated <c>key=value</c>
/// string, while inspect output and older fixtures may use an object or an array of pairs.
/// </summary>
internal static class WslcLabelParser
{
    public static Dictionary<string, string> Parse(JsonElement element, string propertyName = "Labels")
    {
        var labels = new Dictionary<string, string>();
        if (!TryGetProperty(element, propertyName, out var labelsElement))
            return labels;

        switch (labelsElement.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in labelsElement.EnumerateObject())
                    labels[prop.Name] = ValueAsString(prop.Value);
                break;
            case JsonValueKind.String:
                if (!string.IsNullOrWhiteSpace(labelsElement.GetString()))
                    ParsePairs(labelsElement.GetString()!, labels);
                break;
            case JsonValueKind.Array:
                foreach (var item in labelsElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } pair)
                        ParsePairs(pair, labels);
                }
                break;
        }

        return labels;
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
            return true;

        foreach (var candidate in element.EnumerateObject())
        {
            if (candidate.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string ValueAsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Null => string.Empty,
        _ => value.ToString()
    };

    private static void ParsePairs(string raw, Dictionary<string, string> labels)
    {
        foreach (var pair in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
                continue;

            var key = pair[..separator].Trim();
            if (key.Length == 0)
                continue;
            labels[key] = pair[(separator + 1)..].Trim();
        }
    }
}
