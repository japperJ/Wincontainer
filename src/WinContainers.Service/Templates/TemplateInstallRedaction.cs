using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinContainers.Service.Templates;

/// <summary>
/// Removes secret values from installation diagnostics. An installed container's environment is
/// redacted rather than dumped, and any value the installation supplied as a secret is scrubbed
/// from free text such as container logs.
/// </summary>
public static partial class TemplateInstallRedaction
{
    public const string Placeholder = "***";

    private const string EnvironmentProperty = "Env";

    /// <summary>
    /// Redacts environment values (keeping the variable names) from container inspect JSON,
    /// and scrubs every known secret value from any string the document carries — inspect a
    /// running container and the same secret reappears in State.Error, Health.Log and Config.
    /// </summary>
    public static string? RedactInspect(string? inspect, IEnumerable<string>? secrets = null)
    {
        if (string.IsNullOrWhiteSpace(inspect))
        {
            return inspect;
        }

        var known = secrets?.Where(secret => !string.IsNullOrEmpty(secret)).ToArray() ?? [];

        try
        {
            using var document = JsonDocument.Parse(inspect);
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                WriteRedacted(document.RootElement, writer, known);
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }
        catch (JsonException)
        {
            // Not JSON: fall back to scrubbing anything that still looks like an assignment.
            var scrubbed = KeyValuePattern().Replace(inspect, match => $"{match.Groups["name"].Value}={Placeholder}");
            return RedactSecrets(scrubbed, known);
        }
    }

    /// <summary>Removes every known secret value from arbitrary text.</summary>
    public static string? RedactSecrets(string? text, IEnumerable<string>? secrets)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var redacted = text;
        foreach (var secret in secrets ?? [])
        {
            if (string.IsNullOrEmpty(secret))
            {
                continue;
            }

            redacted = redacted.Replace(secret, Placeholder, StringComparison.Ordinal);
        }

        return redacted;
    }

    private static void WriteRedacted(JsonElement element, Utf8JsonWriter writer, IReadOnlyList<string> secrets)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (string.Equals(property.Name, EnvironmentProperty, StringComparison.OrdinalIgnoreCase))
                    {
                        WriteRedactedEnvironment(property.Value, writer, secrets);
                    }
                    else
                    {
                        WriteRedacted(property.Value, writer, secrets);
                    }
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteRedacted(item, writer, secrets);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.String when secrets.Count > 0:
                writer.WriteStringValue(RedactValue(element.GetString(), secrets));
                break;

            // A numeric-looking credential is echoed as a JSON number, which a string-only pass
            // would leave in place; it becomes the placeholder string instead.
            case JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False when secrets.Count > 0
                && secrets.Contains(element.GetRawText(), StringComparer.Ordinal):
                writer.WriteStringValue(Placeholder);
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static string RedactValue(string? value, IReadOnlyList<string> secrets)
    {
        if (value is null)
        {
            return string.Empty;
        }

        foreach (var secret in secrets)
        {
            value = value.Replace(secret, Placeholder, StringComparison.Ordinal);
        }

        return value;
    }

    private static void WriteRedactedEnvironment(
        JsonElement element,
        Utf8JsonWriter writer,
        IReadOnlyList<string> secrets)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var entry = item.GetString() ?? string.Empty;
                    var separator = entry.IndexOf('=');
                    writer.WriteStringValue(separator < 0 ? Placeholder : $"{entry[..separator]}={Placeholder}");
                }
                else
                {
                    WriteRedacted(item, writer, secrets);
                }
            }

            writer.WriteEndArray();
            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in element.EnumerateObject())
            {
                writer.WriteString(property.Name, Placeholder);
            }

            writer.WriteEndObject();
            return;
        }

        writer.WriteStringValue(Placeholder);
    }

    [GeneratedRegex(@"(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<value>[^\s,""\]]+)")]
    private static partial Regex KeyValuePattern();
}
