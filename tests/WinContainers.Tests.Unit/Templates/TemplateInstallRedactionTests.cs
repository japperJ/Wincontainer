using System.Text.Json;
using FluentAssertions;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit.Templates;

/// <summary>
/// Verifies that inspect output never carries a secret the installation supplied, wherever the
/// runtime echoed it: environment, state, health output, plain fields or arrays.
/// </summary>
public sealed class TemplateInstallRedactionTests
{
    private const string Secret = "inspect-secret-do-not-leak";

    [Fact]
    public void RedactInspect_ScrubsAKnownSecretFromEveryJsonPosition()
    {
        var inspect = $$"""
            {
              "Id": "postgres",
              "Command": "run --password {{Secret}} --retry",
              "Config": {
                "Image": "postgres:16",
                "Env": [
                  "POSTGRES_PASSWORD={{Secret}}",
                  "PUID=1000"
                ]
              },
              "State": {
                "Error": "authentication failed for {{Secret}}"
              },
              "Health": {
                "Log": [
                  { "Output": "password={{Secret}} rejected" }
                ]
              },
              "Args": [ "--user", "{{Secret}}" ]
            }
            """;

        var redacted = TemplateInstallRedaction.RedactInspect(inspect, [Secret]);

        redacted.Should().NotContain(Secret);

        using var document = JsonDocument.Parse(redacted!);
        var root = document.RootElement;

        // An Env entry keeps its variable name, but never its value.
        root.GetProperty("Config").GetProperty("Env")[0].GetString().Should().Be("POSTGRES_PASSWORD=***");
        root.GetProperty("Config").GetProperty("Env")[1].GetString().Should().Be("PUID=***");

        // A top-level string field is scrubbed in place.
        root.GetProperty("Command").GetString().Should().Be("run --password *** --retry");

        // So is a nested field that is not Env.
        root.GetProperty("State").GetProperty("Error").GetString()
            .Should().Be("authentication failed for ***");
        root.GetProperty("Health").GetProperty("Log")[0].GetProperty("Output").GetString()
            .Should().Be("password=*** rejected");

        // Array elements are visited too, and their neighbours are untouched.
        root.GetProperty("Args")[0].GetString().Should().Be("--user");
        root.GetProperty("Args")[1].GetString().Should().Be("***");

        // Non-secret values survive.
        root.GetProperty("Id").GetString().Should().Be("postgres");
        root.GetProperty("Config").GetProperty("Image").GetString().Should().Be("postgres:16");
    }

    [Fact]
    public void RedactInspect_ScrubsAKnownSecretFromTheNonJsonFallback()
    {
        var text = $"launch failed: POSTGRES_PASSWORD={Secret}\r\nretry with {Secret}";

        var redacted = TemplateInstallRedaction.RedactInspect(text, [Secret]);

        redacted.Should().Be("launch failed: POSTGRES_PASSWORD=***\r\nretry with ***");
        redacted.Should().NotContain(Secret);
    }

    [Fact]
    public void RedactInspect_ScrubsACredentialThatCarriesNoQuotation()
    {
        var inspect = """{"Pid":12345,"Port":5432,"Password":987654,"Enabled":true}""";

        var redacted = TemplateInstallRedaction.RedactInspect(inspect, ["987654"]);

        using var document = JsonDocument.Parse(redacted!);
        var root = document.RootElement;
        root.GetProperty("Password").GetString().Should().Be("***");
        root.GetProperty("Pid").GetInt32().Should().Be(12345);
        root.GetProperty("Port").GetInt32().Should().Be(5432);
        root.GetProperty("Enabled").GetBoolean().Should().BeTrue();
    }
}
