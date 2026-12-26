using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Scrubs secret-bearing Compose values from runtime diagnostics before they reach review,
/// outcome, REST, MCP, AI, or log boundaries.
/// </summary>
public static class ComposeRedaction
{
    public const string Placeholder = "***";

    public static string Redact(string? text, ComposeDesiredConfiguration? desired)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;

        var secrets = new HashSet<string>(StringComparer.Ordinal);
        if (desired is not null)
        {
            foreach (var service in desired.Services.Values)
            {
                foreach (var value in service.Environment.Values)
                {
                    if (!string.IsNullOrEmpty(value))
                        secrets.Add(value);
                }

                if (service.Build?.BuildArgs is { } buildArgs)
                {
                    foreach (var value in buildArgs.Values)
                    {
                        if (!string.IsNullOrEmpty(value))
                            secrets.Add(value);
                    }
                }

                foreach (var volume in service.Volumes)
                {
                    if (volume.Source.Length >= 2)
                        secrets.Add(volume.Source);
                    if (volume.Target.Length >= 2)
                        secrets.Add(volume.Target);
                }

                foreach (var secretMount in service.Secrets)
                {
                    if (secretMount.Target.Length >= 2)
                        secrets.Add(secretMount.Target);
                }

                foreach (var configMount in service.Configs)
                {
                    if (configMount.Target.Length >= 2)
                        secrets.Add(configMount.Target);
                }
            }

            foreach (var secret in desired.Secrets.Values)
            {
                if (!string.IsNullOrEmpty(secret.Value))
                    secrets.Add(secret.Value);
            }

            foreach (var config in desired.Configs.Values)
            {
                if (!string.IsNullOrEmpty(config.Content))
                    secrets.Add(config.Content);
            }
        }

        var redacted = text;
        foreach (var secret in secrets.OrderByDescending(value => value.Length))
            redacted = redacted.Replace(secret, Placeholder, StringComparison.Ordinal);
        return redacted;
    }
}
